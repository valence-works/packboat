"""Prepare local database grants for an approved Studio import or published preset build."""
import copy
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import uuid
from urllib.request import urlopen
from urllib.parse import urlparse
import prove as pilot
from prove import check, docker, write

_, acs, artifacts, organization, project, build, *options = sys.argv
pilot.org = str(uuid.UUID(organization))
base = Path(artifacts).resolve() / uuid.UUID(organization).hex / uuid.UUID(project).hex
build = uuid.UUID(build)
pin = json.loads((pilot.HERE / "approved-rivetline.json").read_bytes())
folder = base / "preset-builds" / build.hex
bindings = base / "application-bindings" / build.hex
os.umask(0o077)


def digest(path):
    with path.open("rb") as stream:
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
        return "sha256:" + digest.hexdigest()


def prepare(name):
    database = f"{name.lower()}_{build.hex[:8]}" if (folder / "accepted.json").exists() else None
    pilot.provision(name, pilot.invoke("engine"), database=database)
    env = pilot.environments[0]
    env["placement"].rename(pilot.work / "placement.json")
    for alternate in (False, True):
        grant = copy.deepcopy(pilot.data)
        store = grant["stores"][0]
        if alternate:
            store["database"] += "_alternate"
            docker("exec", env["pg"], "createdb", "-U", "postgres", store["database"])
            store["identity"].update(id=pilot.uid(), resourceId=pilot.uid())
        identity = store["identity"]["id"]
        grant["assignments"][0].update(id=pilot.uid(), connectionId=identity,
                                       placement=grant["targets"][0]["placement"])
        write(pilot.work / ("grant-" + uuid.UUID(identity).hex + ".json"), grant)


def cleanup():
    for env in pilot.environments:
        docker("rm", "-fv", env["pg"], required=False)
        docker("network", "rm", env["network"], required=False)


if options == ["--from-release"]:
    check(not bindings.exists(), "Environment grants already installed")
    release = json.loads((folder / "release.json").read_bytes())["release"]
    accepted = json.loads((folder / "accepted.json").read_bytes())
    selection = accepted["selection"]
    evidence = release["evidence"]
    manifest = folder / "output/application-requirements.json"
    image, = release["images"]
    profile = json.loads(pilot.invoke("local-profile", manifest))
    check(accepted["org"] == pilot.org and accepted["project"] == str(uuid.UUID(project))
          and selection["reviewId"] == release["buildId"] == str(build)
          and selection["preset"] == release["preset"] and selection["capabilities"] == release["capabilities"]
          and release["application"] == profile["preset"]
          and image["reference"] == release["repository"] + "@" + profile["image"]
          and profile["image"] == pin["imageDigest"]
          and profile["requirements"] == evidence["application-requirements.json"] == digest(manifest)
          and digest(folder / "plan.json") == evidence["plan.json"]
          and digest(folder / "distribution.lock.json") == evidence["distribution.lock.json"]
          and digest(folder / "output/build-receipt.json") == evidence["build-receipt.json"],
          "Expected an approved published build in this project")
    # Keep the application and mapping checks above separate from the release's preset identity.
    profile.update(preset=release["preset"], revision=release["revision"])
    bindings.parent.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=base) as temp:
        pilot.work = Path(temp) / "bindings"
        pilot.work.mkdir()
        write(pilot.work / "local-deployment.json", profile)
        try:
            prepare("Development")
            pilot.work.rename(bindings)
        except BaseException:
            cleanup()
            raise
    print("Prepared Development for published build", build)
    sys.exit(0)


if options:
    check(len(options) == 2 and options[0] == "--add-environment", "Expected --add-environment NAME")
    name = options[1]
    check(name.isascii() and name.isalpha() and len(name) <= 32, "Use a short alphabetic pilot environment name")
    release = json.loads((folder / "release.json").read_bytes())["release"]
    profile = json.loads((bindings / "local-deployment.json").read_bytes())
    check(release["buildId"] == str(build) and release["evidence"]["application-requirements.json"] == profile["requirements"]
          and release["images"][0]["reference"].endswith("@" + profile["image"]) and profile["image"] == pin["imageDigest"],
          "Use the existing approved release")
    extra = bindings / "placements"
    extra.mkdir(exist_ok=True)
    for path in [bindings / "placement.json", *extra.glob("*/placement.json")]:
        check(json.loads(path.read_bytes())["environmentName"].casefold() != name.casefold(), "Environment already installed")
    with tempfile.TemporaryDirectory(dir=base) as temp:
        pilot.work = Path(temp) / "bindings"
        pilot.work.mkdir()
        try:
            prepare(name)
            placement = json.loads((pilot.work / "placement.json").read_bytes())
            pilot.work.rename(extra / uuid.UUID(placement["id"]).hex)
        except BaseException:
            cleanup()
            raise
    print("Prepared", name, "for published build", build)
    sys.exit(0)


check(base.is_dir() and not folder.exists() and not bindings.exists(), "Use a fresh build in an existing project")
source = os.environ["RIVETLINE_ORIGIN"]
check(urlparse(source).hostname == "127.0.0.1" and urlparse(source).scheme == "http", "Use local Studio")
url = f"{source}/api/builds/{build}"
with tempfile.TemporaryDirectory(dir=base) as temp:
    root = Path(temp)
    imported = root / "import"
    output = imported / "output"
    output.mkdir(parents=True)
    metadata = json.load(urlopen(url, timeout=15))
    check(metadata["status"] == "Verified" and not metadata["archived"] and metadata["id"] == str(build)
          and metadata["requirementsDigest"] == pin["planDigest"], "Unexpected build")
    manifest = output / "application-requirements.json"
    receipt = output / "build-receipt.json"
    lock = imported / "distribution.lock.json"
    for kind, path in [("requirements", manifest), ("receipt", receipt), ("lock", lock)]:
        path.write_bytes(urlopen(url + "/downloads/" + kind, timeout=20).read())
    record = json.loads(receipt.read_bytes())
    check(record == metadata["receipt"] and digest(lock) == record["lockSha256"], "Build evidence changed")
    target, = record["targets"]
    check(target["imageManifestDigest"] == pin["imageDigest"] and target["archive"] == "server.oci.tar",
          "Unexpected target")
    profile = json.loads(pilot.invoke("local-profile", manifest))
    archive = output / target["archive"]
    with urlopen(url + "/downloads/oci", timeout=120) as response, archive.open("wb") as stream:
        shutil.copyfileobj(response, stream)
    check(digest(archive) == target["archiveSha256"], "Archive changed")
    write(imported / "import.json", dict(buildId=str(build), title="Essentials + Decisions",
          org=pilot.org, project=str(uuid.UUID(project)), requirements=digest(manifest), receipt=digest(receipt)))
    pilot.work = root / "bindings"
    pilot.work.mkdir()
    write(pilot.work / "local-deployment.json", profile)
    try:
        prepare("Development")
        folder.parent.mkdir(exist_ok=True)
        bindings.parent.mkdir(exist_ok=True)
        pilot.work.rename(bindings)
        imported.rename(folder)
    except BaseException:
        cleanup()
        raise
    print("Staged verified build", build, "and disposable PostgreSQL grants for", project)
