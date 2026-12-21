"""Install one approved Studio build and two local database grants. No build or publication."""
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

_, acs, artifacts, organization, project, build = sys.argv
pilot.org = str(uuid.UUID(organization))
base = Path(artifacts).resolve() / uuid.UUID(organization).hex / uuid.UUID(project).hex
build = uuid.UUID(build)
source = os.environ["RIVETLINE_ORIGIN"]
check(urlparse(source).hostname == "127.0.0.1" and urlparse(source).scheme == "http", "Use local Studio")
url = f"{source}/api/builds/{build}"
pin = json.loads((pilot.HERE / "approved-rivetline.json").read_bytes())
folder = base / "preset-builds" / build.hex
bindings = base / "application-bindings" / build.hex
check(base.is_dir() and not folder.exists() and not bindings.exists(), "Use a fresh build in an existing project")
os.umask(0o077)


def digest(path):
    with path.open("rb") as stream:
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
        return "sha256:" + digest.hexdigest()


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
        pilot.provision("Development", pilot.invoke("engine"))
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
        folder.parent.mkdir(exist_ok=True)
        bindings.parent.mkdir(exist_ok=True)
        pilot.work.rename(bindings)
        imported.rename(folder)
    except BaseException:
        for env in pilot.environments:
            docker("rm", "-fv", env["pg"], required=False)
            docker("network", "rm", env["network"], required=False)
        raise
    print("Staged verified build", build, "and disposable PostgreSQL grants for", project)
