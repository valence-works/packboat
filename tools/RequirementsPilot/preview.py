"""Run a private local Packboat preview until interrupted. First argument is the ACS checkout."""
import base64
import copy
import hashlib
import json
import os
from pathlib import Path
import secrets
import signal
import subprocess
import sys
import time
from urllib.request import urlopen
import uuid

import prove as pilot
from prove import HERE, check, docker, write

ROOT = HERE.parents[1]
PORT = int(os.environ.get("PACKBOAT_PREVIEW_PORT", "15891"))
URL = f"http://127.0.0.1:{PORT}"
RUNNER = f"http://127.0.0.1:{PORT + 1}"
OUTPUT = Path(sys.argv[2]).resolve() if len(sys.argv) == 3 else None
SOURCE = dict(origin=os.environ["RIVETLINE_ORIGIN"], recipe=str(uuid.UUID(os.environ["RIVETLINE_RECIPE"])))
PIN = json.loads((HERE / "approved-rivetline.json").read_bytes())


def wait(url, process=None):
    for _ in range(120):
        if process and process.poll() is not None:
            raise RuntimeError("Local service exited")
        try:
            with urlopen(url, timeout=1) as response:
                if response.status == 200:
                    return
        except OSError:
            time.sleep(.5)
    raise RuntimeError("Service unavailable: " + url)


def prepare(directory, placement):
    name, pid = placement["name"], placement["id"]
    folder = directory / pilot.org.replace("-", "") / pid.replace("-", "")
    folder.mkdir(mode=0o700, parents=True)
    pilot.work = folder
    pilot.data.update(targets=[], stores=[], assignments=[])
    pilot.provision(name, pilot.invoke("engine"), (pid, placement["environmentId"]))
    env = pilot.environments[-1]
    env["folder"] = folder
    env["placement"].rename(folder / "placement.json")
    (folder / "import-image").write_text(PIN["imageDigest"])
    write(folder / "studio.json", dict(**SOURCE, planDigest=PIN["planDigest"]))
    # Two individually approved, empty databases on one environment-private server.
    for index in range(2):
        grant = copy.deepcopy(pilot.data)
        store = grant["stores"][0]
        if index:
            store["database"] += "_alternate"
            docker("exec", env["pg"], "createdb", "-U", "postgres", store["database"])
            store["identity"].update(id=pilot.uid(), resourceId=pilot.uid())
        identity = store["identity"]["id"]
        grant["assignments"][0].update(id=pilot.uid(), connectionId=identity, placement=pid)
        write(folder / ("grant-" + uuid.UUID(identity).hex + ".json"), grant)


def qualify(info):
    OUTPUT.mkdir(parents=True, exist_ok=True)
    subprocess.run(["node", HERE / "preview.mjs", URL, info, "exercise"], check=True,
                   env={**os.environ, "PACKBOAT_SCREENSHOTS": str(OUTPUT)})
    for index, env in enumerate(pilot.environments):
        folder = env["folder"]
        launch = env["launch"] = json.loads((folder / "current.json").read_bytes())
        env["db"] += "_alternate" if index == 0 else ""
        check(launch["databases"] == [env["db"]] and launch["imageDigest"] == PIN["imageDigest"], "Wrong binding")
        check(launch["studioBuild"] == pilot.environments[0]["launch"]["studioBuild"], "Build changed")
        check(hashlib.sha256((folder / "application-requirements.json").read_bytes()).hexdigest() ==
              launch["manifestSha256"][7:], "Stored manifest changed")
        for kind, field in [("requirements", "manifestSha256"), ("oci", "archiveSha256")]:
            digest = hashlib.sha256()
            with urlopen(f'{SOURCE["origin"]}/api/builds/{launch["studioBuild"]}/downloads/{kind}', timeout=60) as response:
                for chunk in iter(lambda: response.read(1024 * 1024), b""):
                    digest.update(chunk)
            check("sha256:" + digest.hexdigest() == launch[field], "Artifact changed")
    pilot.verify_deployments()
    write(OUTPUT / "interactive.json", dict(isolatedStores=True, restartReadback=True, deployments=[
        dict(**env["launch"], runtime=env["result"]) for env in pilot.environments]))


def preview():
    root = pilot.work
    directory = root / "placements"
    realm = json.loads((ROOT / "src/AppHost/Realms/nuplane-realm.json").read_bytes())
    client = realm["clients"][0]
    client["redirectUris"] = [URL + "/signin-oidc"]
    client["attributes"]["post.logout.redirect.uris"] = URL + "/signout-callback-oidc"
    source = write(root / "realm.json", realm)
    source.chmod(0o644)  # Keycloak reads the stock development realm as its own user.
    processes = []
    containers = []

    def container(image, port, options=(), args=()):
        cid = docker("run", "-d", "--pull=never", "-p", f"127.0.0.1::{port}", *options, image, *args)
        containers.append(cid)
        return docker("port", cid, str(port) + "/tcp")

    def start(project, url, **settings):
        cwd = ROOT / "src" / project
        assembly = "Nuplane.Portal" + (".Runner" if project == "Runner" else "")
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT="Development", ASPNETCORE_URLS=url,
                   Portal__Artifacts=str(root / "artifacts"), Logging__LogLevel__Default="Warning", **settings)
        proc = subprocess.Popen(["dotnet", cwd / "bin/Debug/net10.0" / (assembly + ".dll")], cwd=cwd, env=env)
        processes.append(proc)
        wait(url + "/health", proc)

    try:
        address = container("quay.io/keycloak/keycloak:26.5.6", 8080,
                            [f"--volume={source}:/opt/keycloak/data/import/nuplane-realm.json:ro"], ["start-dev", "--import-realm"])
        registry = container("registry:2", 5000)
        issuer = f"http://{address}/realms/nuplane"
        wait(issuer + "/.well-known/openid-configuration")
        start("Runner", RUNNER, Runner__Token=pilot.token, Runner__Registry=registry,
              Runner__RequirementsPilot__Directory=str(directory), Runner__RequirementsPilot__Assembly=str(pilot.PILOT))
        start("Portal", URL, ASPNETCORE_WEBROOT=str(ROOT / "src/Web/dist"),
              ConnectionStrings__Portal=f"Data Source={root / 'portal.db'};Foreign Keys=True", Portal__Database="Sqlite",
              Identity__Authority=issuer, Identity__ClientSecret="nuplane-local-development",
              Identity__OperatorSubjects__0="33333333-3333-4333-8333-333333333333",
              Workspace__CredentialKey=base64.b64encode(secrets.token_bytes(32)).decode(),
              Workspace__DevelopmentRegistry=registry, Berth__Endpoint=RUNNER + "/", Berth__Token=pilot.token,
              Berth__RequirementsPilot="true")
        info = root / "placements.json"
        subprocess.run(["node", HERE / "preview.mjs", URL, info, "setup"], check=True)
        setup = json.loads(info.read_bytes())
        pilot.org = setup["org"]
        for placement in setup["placements"]:
            prepare(directory, placement)
        print(f'{URL}/?view=deployments&organization={pilot.org}', flush=True)
        if OUTPUT:
            qualify(info)
        else:
            while all(p.poll() is None for p in processes):
                time.sleep(2)
    finally:
        for proc in reversed(processes):
            proc.terminate()
            proc.wait(timeout=20)
        for cid in containers:
            docker("rm", "-f", "-v", cid, required=False)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    pilot.run(preview, save=False)
