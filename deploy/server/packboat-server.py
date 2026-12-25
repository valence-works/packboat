#!/usr/bin/env python3
"""Dedicated Packboat web server. Requires Linux, Python 3.10+, systemd and local Docker."""
import argparse
import fcntl
import getpass
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import stat
import subprocess
import sys
import time
from urllib.parse import urlsplit
from uuid import UUID

ROOT = Path('/var/lib/packboat-server')
STATE = ROOT / 'state.json'
CONFIG = ROOT / 'gateway' / 'Caddyfile'
GATEWAY = 'packboat-web-gateway'
OWNER = 'io.packboat.server'
CADDY = 'caddy:2.11.9-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0'
LABEL = r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?'
SOURCE = r'[a-z0-9][a-z0-9.-]+(?::[0-9]{1,5})?(?:/[a-z0-9][a-z0-9._-]*)+'
UNIT = Path('/etc/systemd/system/packboat-server.service')
SCRIPT = Path('/usr/local/lib/packboat-server.py')


class Refused(Exception):
    pass


def require(test, code='server'):
    if not test:
        raise Refused(code)


def write(path, content):
    tmp = path.with_suffix('.tmp')
    with tmp.open('w') as stream:
        stream.write(content)
        stream.flush()
        os.fsync(stream.fileno())
    tmp.replace(path)
    fd = os.open(path.parent, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def docker(*args, stdin=None, timeout=30):
    # No shell, remote context or arbitrary Docker options from the control plane.
    result = subprocess.run(['docker', '--host=unix:///var/run/docker.sock', *args],
                            input=stdin, capture_output=True, timeout=timeout, text=True)
    require(result.returncode == 0, 'image' if args[0] == 'pull' else 'server')
    return result.stdout.strip()


def post(state, method, data, key=None):
    origin = urlsplit(state['portal'])
    connection = http.client.HTTPSConnection if origin.scheme == 'https' else http.client.HTTPConnection
    client = connection(origin.hostname, origin.port, timeout=12)
    try:
        client.request('POST', '/server-agent/' + state['org'] + '/' + method, json.dumps(data),
                       {'Content-Type': 'application/json', 'Authorization': 'Bearer ' + (key or state['credential'])})
        response = client.getresponse()
        require(response.status == 200, 'pairing or authorization rejected' if response.status == 401 else 'portal unavailable')
        return json.loads(response.read(512 * 1024))
    finally:
        client.close()


def name(release):
    return 'pb-web-' + UUID(release['id']).hex


def owned(state, obj):
    info = json.loads(docker('inspect', '--type=container', obj))[0]
    require((info['Config'].get('Labels') or {}).get(OWNER) == state['owner'])
    return info


def render(state):
    # Every route points to an immutable container name. Unrelated port reuse cannot redirect traffic.
    lines = ['{', '  admin localhost:2019', '  persist_config off', '  servers {',
             '    strict_sni_host on', '    protocols h1 h2', '  }']
    if state['local']:
        lines += ['  local_certs', '  skip_install_trust', '  auto_https disable_redirects']
    lines += ['}', ':8080 {', '  respond 404', '}']
    for label, site in sorted(state['sites'].items()):
        if not site['connected']:
            continue
        require(re.fullmatch(LABEL, label))
        release = site['current']
        port = release['service']['port']
        require(type(port) is int and 0 < port < 65536)
        lines.append('https://' + label + '.' + state['zone'] + ' {')
        if state['local']:
            lines.append('  tls internal')
        lines += ['  reverse_proxy ' + name(release) + ':' + str(port), '}']
    return '\n'.join(lines) + '\n'


def gateway(state):
    info = owned(state, GATEWAY)
    require(info['State']['Running'] and info['Id'] == state['gateway'] and info['Config']['Image'] == CADDY)
    return info


def route(state):
    gateway(state)
    write(CONFIG, render(state))
    docker('exec', state['gateway'], 'caddy', 'reload', '--config', '/etc/caddy/Caddyfile')


def provision(state):
    docker('version', '--format', '{{.Server.Version}}')
    write(CONFIG, render(state))
    ports = ['-p', '127.0.0.1:8443:443'] if state['local'] else ['-p', '80:80', '-p', '443:443']
    state['gateway'] = docker('run', '-d', '--name', GATEWAY, '--restart=unless-stopped', '--label',
                              OWNER+'='+state['owner'], *ports, '-v', str(CONFIG.parent)+':/etc/caddy:ro',
                              '-v', str(ROOT/'tls')+':/data', CADDY, timeout=180)
    for attempt in range(10):
        try:
            route(state)
            return
        except Refused:
            if attempt == 9:
                raise
            time.sleep(.5)


def inputs(release):
    service = release['service']
    keys = {s['name'] for s in service['settings'] if s['secret']}
    supplied = {}
    if keys:
        v = release['version']
        require(type(v['version']) is int)
        path = ROOT/'secrets'/str(UUID(v['id']))/(str(v['version'])+'.json')
        try:
            meta = path.lstat()
            require(stat.S_ISREG(meta.st_mode) and meta.st_uid == 0 and not meta.st_mode & 0o077 and meta.st_size <= 65536, 'secrets')
            supplied = json.loads(path.read_text())
            require(isinstance(supplied, dict) and supplied.keys() == keys, 'secrets')
        except (OSError, ValueError):
            raise Refused('secrets') from None
    lines = []
    for setting in service['settings']:
        k = setting['name']
        v = supplied[k] if setting['secret'] else setting['value']
        require(re.fullmatch(r'[A-Za-z_][A-Za-z0-9_]{0,63}', k) and isinstance(v, str)
                and not any(c in v for c in '\r\n\0'), 'secrets')
        lines.append(k + '=' + v)
    return '\n'.join(lines) + '\n'


def reference(state, release):
    image = release['service']['image']
    repo = image['registry']+'/'+image['repository']
    require(re.fullmatch(SOURCE, repo) and (repo == state['prefix'] or repo.startswith(state['prefix']+'/')), 'image')
    require(re.fullmatch(r'sha256:[a-f0-9]{64}', image['digest']), 'image')
    return repo+'@'+image['digest']


def deploy(state, release):
    env = inputs(release)
    ref = reference(state, release)
    service, obj = release['service'], name(release)
    require(service['restart'] == 'always' and not service.get('mount'))
    args = []
    if service.get('user'):
        require(re.fullmatch(r'[A-Za-z0-9_][A-Za-z0-9_-]{0,63}', service['user']))
        args = ['--user', service['user']]
    # A previous invocation may have been interrupted before the acknowledged save.
    discard(state, release)
    docker('pull', ref, timeout=240)
    require(not json.loads(docker('image', 'inspect', '--format', '{{json .Config.Volumes}}', ref)), 'storage')
    docker('network', 'create', '--label', OWNER+'='+state['owner'], obj)
    docker('network', 'connect', obj, state['gateway'])
    docker('run', '-d', '--name', obj, '--label', OWNER+'='+state['owner'], '--network', obj,
           '--restart=unless-stopped', '--security-opt=no-new-privileges', '--cap-drop=ALL',
           '--pids-limit=256', '--memory=512m', '--log-opt=max-size=10m', '--log-opt=max-file=3',
           '--env-file=/dev/stdin', *args, ref, stdin=env)


def healthy(state, label, release):
    try:
        service, obj = release['service'], name(release)
        info = owned(state, obj)
        require(info['State']['Running'] and info['Config']['Image'] == reference(state, release))
        addr = info['NetworkSettings']['Networks'][obj]['IPAddress']
        require(addr and type(service['port']) is int and 0 < service['port'] < 65536)
        path = service.get('readiness') or service['path']
        require(path.startswith('/') and not path.startswith('//'))
        client = http.client.HTTPConnection(addr, service['port'], timeout=2)
        try:
            client.request('GET', path, headers={'Host':label+'.'+state['zone'], 'X-Forwarded-Proto':'https'})
            return 200 <= client.getresponse().status < 300
        finally:
            client.close()
    except (OSError, KeyError, ValueError, Refused, http.client.HTTPException, subprocess.SubprocessError):
        return False


def discard(state, release):
    obj = name(release)
    if docker('ps', '-aq', '--filter', 'name=^/'+obj+'$'):
        info = owned(state, obj)
        require(info['Config']['Image'] == reference(state, release))
        docker('rm', '-f', info['Id'])
    if obj in docker('network', 'ls', '--format', '{{.Name}}').splitlines():
        net = json.loads(docker('network', 'inspect', obj))[0]
        require(net['Labels'].get(OWNER) == state['owner'])
        if state['gateway'] in (net.get('Containers') or {}):
            docker('network', 'disconnect', net['Id'], state['gateway'])
        docker('network', 'rm', net['Id'])


def save(state):
    write(STATE, json.dumps(state))


def apply(state, cmd):
    label = cmd['label']
    require(cmd['revision'] == state['revision'] and re.fullmatch(LABEL, label))
    before, after = cmd['before'], cmd['after']
    require(state['sites'].get(label) == before)
    action = cmd['action']
    require(action in ('deploy', 'update', 'rollback', 'disconnect', 'connect', 'remove'))
    require(after and after['label'] == label if action != 'remove' else not before['connected'] and after is None)
    if action in ('update', 'deploy'):
        require(after['current']['id'] not in {r['id'] for s in state['sites'].values()
                                                for r in (s['current'], s['previous']) if r})
    elif action == 'rollback':
        require(before['previous'] and after['current'] == before['previous'] and after['previous'] == before['current'])
    elif after:
        require(after == dict(before, connected=action == 'connect'))
    pending = dict(state, revision=cmd['id'], sites=dict(state['sites']), failure=None, cleanup=[])
    if after:
        pending['sites'][label] = after
    else:
        del pending['sites'][label]
    try:
        require(time.time() < cmd['expires'], 'expired')
        gateway(state)
        if action in ('deploy', 'update'):
            candidate = after['current']
            # A crash while staging leaves a named candidate for recovery, never a new approved route.
            state['cleanup'] = [candidate]
            save(state)
            deploy(state, candidate)
        if after and after['connected']:
            for _ in range(20):
                if healthy(state, label, after['current']):
                    break
                time.sleep(1)
            else:
                raise Refused('health')
        route(pending)
        retained = [after['current'], after['previous']] if after else []
        if before:
            pending['cleanup'] = [r for r in [before['current'], before['previous']] if r and r not in retained]
    except (OSError, ValueError, Refused, subprocess.SubprocessError) as err:
        route(state)
        pending = dict(state, revision=cmd['id'], failure=str(err) if isinstance(err, Refused) else 'server')
    save(pending)
    return pending


def run():
    state = json.loads(STATE.read_text())
    require(docker('info', '--format', '{{.ID}}') == state['engine'])
    route(state)  # Repair an interrupted reload using the last committed transaction.
    while True:
        try:
            gateway(state)
            if state['cleanup']:
                for release in state['cleanup']:
                    discard(state, release)
                state['cleanup'] = []
                save(state)
            ready = [key for key, site in state['sites'].items()
                     if site['connected'] and healthy(state, key, site['current'])]
            response = post(state, 'sync', dict(revision=state['revision'], failure=state.get('failure'),
                                                healthy=ready, gateway=True))
        except (OSError, Refused, ValueError, http.client.HTTPException, subprocess.SubprocessError) as err:
            print('Unable to synchronize:', type(err).__name__, file=sys.stderr)
            time.sleep(5)
            continue
        if response.get('command'):
            state = apply(state, response['command'])
        else:
            time.sleep(3)


def install(args):
    origin = urlsplit(args.portal)
    require(origin.hostname and not origin.username and not origin.password and origin.path in ('', '/')
            and not origin.query and not origin.fragment and
            (origin.scheme == 'https' or (args.local and origin.scheme == 'http' and origin.hostname == '127.0.0.1')),
            'use the HTTPS portal origin')
    require(args.zone.endswith('.test') == args.local and 2 <= len(args.zone.split('.'))
            and len(args.zone) <= 189 and all(re.fullmatch(LABEL, part) for part in args.zone.split('.')), 'invalid zone')
    require(not ROOT.exists() and not UNIT.exists() and not SCRIPT.exists(), 'an installation already exists')
    org = str(UUID(args.workspace))
    platform = docker('version', '--format', '{{.Server.Os}}/{{.Server.Arch}}')
    require(platform in ('linux/amd64','linux/arm64'), 'unsupported Docker engine')
    prefix = args.allow or input('Allowed registry/repository or namespace (e.g. docker.io/team): ').strip()
    require(re.fullmatch(SOURCE, prefix) and len(prefix) <= 255, 'invalid image source')
    code = getpass.getpass('One-time pairing code: ') if sys.stdin.isatty() else sys.stdin.readline().strip()
    require(re.fullmatch(r'[0-9a-f]{64}', code), 'invalid pairing code')
    state = dict(portal=args.portal, org=org, prefix=prefix, credential=secrets.token_hex(32),
                 engine=docker('info', '--format', '{{.ID}}'), owner=secrets.token_hex(16),
                 sites={}, cleanup=[], local=args.local, zone=args.zone)
    ROOT.mkdir(mode=0o700)
    try:
        for folder in ('gateway', 'tls', 'secrets'):
            (ROOT/folder).mkdir()
        provision(state)
        reply = post(state, 'pair', dict(domain=args.zone, credential=state['credential'], platform=platform,
                                         prefix=prefix, port=8443 if args.local else 443), code)
    except Exception:
        if state.get('gateway'):
            docker('rm', '-f', '-v', state['gateway'])
        shutil.rmtree(ROOT)
        raise
    state['revision'] = reply['revision']
    save(state)
    SCRIPT.parent.mkdir(parents=True, exist_ok=True)
    write(SCRIPT, Path(__file__).read_text())
    write(UNIT, """[Unit]
Description=Packboat web server agent
After=docker.service network-online.target
Wants=docker.service network-online.target
[Service]
ExecStart=/usr/bin/python3 -I /usr/local/lib/packboat-server.py run
Restart=always
RestartSec=5
UMask=0077
NoNewPrivileges=true
[Install]
WantedBy=multi-user.target
""")
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
    subprocess.run(['systemctl', 'enable', '--now', UNIT.name], check=True)
    print('Server paired. Return to Packboat to review the first deployment.')


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest='action', required=True)
    setup = actions.add_parser('install')
    for key in ('portal', 'workspace', 'zone'):
        setup.add_argument('--'+key, required=True)
    setup.add_argument('--allow')
    mode = setup.add_mutually_exclusive_group(required=True)
    mode.add_argument('--local', action='store_true', help='Loopback HTTPS with a private .test certificate')
    mode.add_argument('--public', action='store_true', help='Publish ports 80/443 with automatic HTTPS')
    actions.add_parser('run')
    args = parser.parse_args()
    require(os.geteuid() == 0 and sys.platform == 'linux', 'run as root on the dedicated Linux server')
    with open('/run/packboat-server.lock', 'w') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | (fcntl.LOCK_NB if args.action == 'install' else 0))
        if args.action == 'install':
            install(args)
        else:
            run()


if __name__ == '__main__':
    try:
        main()
    except Refused as err:
        sys.exit('Packboat could not proceed: '+str(err))
    except (OSError, ValueError, http.client.HTTPException, subprocess.SubprocessError) as err:
        sys.exit('Packboat operation failed: '+type(err).__name__)
