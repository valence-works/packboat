"""Qualify two independently configured applications; optionally export verified AMD64 archives for staging."""
import argparse
import base64
import hashlib
from html import escape
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import tempfile
from urllib.request import urlopen

from qualify import (REGISTRY, ROOT, UPSTREAM, VERSION, build_base, build_profile, http, pack, run, shell_profile, start)

PILOT = Path(__file__).parent / "pilot"
PORTALS = json.loads((PILOT / "portals.json").read_text())


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def inspect(url, token, portal, release, version, record):
    active = http(url + "/notice", token=token)
    assert (active["tenant"], active["channel"], active["version"], active["aspects"]["Message"]["text"]) == (
        portal["tenant"], portal["channel"], version, record)
    with urlopen(url.removesuffix("/resources") + "/portal", timeout=10) as response:
        page = response.read().decode()
    for value in (portal["releases"][release - 1]["desk"], f"Release {release}", f"Version {version}", record):
        assert escape(value) in page, "The rendered portal did not show the expected release and active record."
    return active


def write(url, token, value, version, uses_elsa):
    result = http(url + "/notice", "PUT", token, {"value": value})
    assert result["resourceId"] == "notice" and result["version"] == version
    assert bool(result["workflowId"]) == uses_elsa
    return result["workflowId"]


def verify_deployments(builds, work, containers, package_hash):
    data = {}
    tokens = {}
    running = {}
    loaded = set()
    for key in PORTALS:
        data[key] = work / (key + "-db")
        data[key].mkdir()
        tokens[key] = secrets.token_urlsafe(32)

    def deploy(key, release):
        if key in running:
            killed, _ = running[key]
            run("docker", "rm", "-f", killed)
            containers.remove(killed)
        running[key] = start(builds[key][release - 1]["image"], data[key], tokens[key], containers, path=PORTALS[key]["slug"])
        _, url = running[key]
        evidence = http(url + "/package", token=tokens[key])
        assert evidence["sha512"] == package_hash and evidence["packagedAssembly"] == evidence["loadedAssembly"]
        loaded.add(evidence["loadedAssembly"])
        return url

    observations = {}
    for key, other in [("beacon", "linden"), ("linden", "beacon")]:
        portal = PORTALS[key]
        url = deploy(key, 1)
        http(url + "/notice", token=tokens[key], expected=404)
        http(url + "/notice", "PUT", None, {"value": "denied"}, 401)
        http(url + "/notice", "PUT", tokens[other], {"value": "denied"}, 401)
        observations[key] = {"initialWorkflow": write(url, tokens[key], portal["initialRecord"], 1, portal["host"] == "Elsa")}
        inspect(url, tokens[key], portal, 1, 1, portal["initialRecord"])

    for key, other in [("beacon", "linden"), ("linden", "beacon")]:
        portal, neighbor = PORTALS[key], PORTALS[other]
        untouched = running[other]
        other_release, other_version, other_record = (1, 1, neighbor["initialRecord"]) if key == "beacon" else (2, 2, neighbor["updatedRecord"])
        url = deploy(key, 2)
        inspect(url, tokens[key], portal, 2, 1, portal["initialRecord"])
        assert running[other] == untouched
        inspect(untouched[1], tokens[other], neighbor, other_release, other_version, other_record)
        observations[key]["upgradedWorkflow"] = write(url, tokens[key], portal["updatedRecord"], 2, portal["host"] == "Elsa")
        inspect(url, tokens[key], portal, 2, 2, portal["updatedRecord"])
        inspect(untouched[1], tokens[other], neighbor, other_release, other_version, other_record)

    assert len(loaded) == 1
    return {"loadedAssemblySha256": loaded.pop(), "independentStorage": True, "crossCredentialStatus": 401, "activations": observations}


def qualify(work, env, containers, images, platform, export, run_local):
    package = pack(work, env, business_pilot=True)
    package_hash = base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode()
    shutil.copytree(Path(__file__).parent, work / "consumer", ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
    run("dotnet", "build", ROOT / "src/Runner", f"-p:RestoreConfigFile={work / 'public.config'}", env=env)
    registry = run("docker", "run", "-d", "-p", "127.0.0.1::5000", REGISTRY)
    containers.append(registry)
    address = run("docker", "port", registry, "5000/tcp")
    builds, graphs = {}, {}
    for key, portal in PORTALS.items():
        reference, graphs[key] = build_base(work, portal["host"], address, platform, env, images, business_pilot=True)
        builds[key] = []
        for number, release in enumerate(portal["releases"], 1):
            settings = {field[0].upper() + field[1:]: value for field, value in release.items()}
            settings["Release"] = f"Release {number}"
            profile = shell_profile(portal["tenant"], portal["channel"], portal["slug"], BusinessPortal=settings)
            result = build_profile(work, reference, platform, package, package_hash, profile, env, images)
            result["settingsSha256"] = hashlib.sha256(json.dumps(profile).encode()).hexdigest()
            result["archiveSha256"] = sha256(result["archive"])
            if export:
                shutil.copyfile(result["archive"], export / f"{key}-{number}.tar")
            builds[key].append(result)
            print(f"{key} release {number} → {result['image']}", flush=True)

    releases = [item for items in builds.values() for item in items]
    assert len({item["image"] for item in releases}) == 4
    assert len({item["settingsSha256"] for item in releases}) == 4
    assert all(item["package"]["sha512"] == package_hash for item in releases)
    shared = graphs["beacon"] & graphs["linden"]
    assert {f"aster.core/{VERSION}", f"aster.persistence.sqlitejson/{VERSION}",
            f"aster.persistence.sqlserverjson/{VERSION}", "cshells.aspnetcore/0.0.36"} <= shared
    receipt = {"source": UPSTREAM, "platform": platform, "asterCore": {"version": VERSION, "archiveSha512": package_hash},
               "sharedDependencies": sorted(shared),
               "portals": {key: {"totalDependencyIdentities": len(graphs[key]),
                                 "exclusiveDependencies": sorted(graphs[key] - shared),
                                 "releases": [{f: v for f, v in item.items() if f != "archive"} for item in items]}
                           for key, items in builds.items()}}
    if run_local:
        receipt["localDeployment"] = verify_deployments(builds, work, containers, package_hash)
    if export:
        (export / "builds.json").write_text(json.dumps(receipt, indent=2) + "\n")
    print(json.dumps(receipt, indent=2), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", choices=["linux/amd64", "linux/arm64"])
    parser.add_argument("--export", type=Path, help="directory for verified image archives and the build receipt")
    parser.add_argument("--only-build", action="store_true", help="prepare image archives for provider qualification")
    options = parser.parse_args()
    if options.only_build and not options.export:
        parser.error("--only-build requires --export")
    if options.export:
        options.export.mkdir(parents=True, exist_ok=True)
    platform = options.platform or run("docker", "version", "--format", "{{.Server.Os}}/{{.Server.Arch}}")
    containers, images = [], []
    with tempfile.TemporaryDirectory(prefix="packboat-business-portals-") as directory:
        work = Path(directory).resolve()
        env = {**os.environ, "NUGET_PACKAGES": str(work / "packages"), "DOTNET_CLI_HOME": str(work / "dotnet")}
        try:
            qualify(work, env, containers, images, platform, options.export, not options.only_build)
        finally:
            for container in reversed(containers):
                subprocess.run(["docker", "rm", "-fv", container], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for tag in reversed(images):
                subprocess.run(["docker", "image", "rm", tag], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
