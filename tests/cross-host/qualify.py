"""Build and run the same pinned Aster package in two independent Packboat images."""
import base64
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import sqlite3
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from uuid import uuid4
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
UPSTREAM = "6e26c7fe4f956c90045ed8c8f8e9e49eda94a722"
VERSION = "0.1.0-packboat.6e26c7f"
BASE = "mcr.microsoft.com/dotnet/aspnet@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c"
REGISTRY = "registry@sha256:a3d8aaa63ed8681a604f1dea0aa03f100d5895b6a58ace528858a7b332415373"
RUNNER = ROOT / "src/Runner/bin/Debug/net10.0/Nuplane.Portal.Runner.dll"


def run(*args, cwd=None, env=None):
    command = [str(arg) for arg in args]
    result = subprocess.run(command, cwd=cwd, env=env, capture_output=True, text=True)
    if result.returncode:
        diagnostics = (result.stdout + "\n" + result.stderr).strip()
        raise RuntimeError(f"{command[0]} {command[1]} exited {result.returncode}\n{diagnostics[-3000:]}")
    return result.stdout.strip()


def config(path, feed=None):
    root = ET.Element("configuration")
    sources = ET.SubElement(root, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
    if feed:
        ET.SubElement(sources, "add", key="prototype", value=str(feed))
        mapping = ET.SubElement(root, "packageSourceMapping")
        for key, pattern in [("prototype", "Aster.*"), ("nuget.org", "*")]:
            ET.SubElement(ET.SubElement(mapping, "packageSource", key=key), "package", pattern=pattern)
    ET.ElementTree(root).write(path)


def pack(work, env, *, business_pilot=False):
    checkout = work / "aster"
    checkout.mkdir()
    run("git", "init", "-q", cwd=checkout)
    run("git", "-c", "credential.helper=", "-c", "credential.interactive=false", "fetch", "--depth=1",
        "https://github.com/valence-works/aster.git", UPSTREAM, cwd=checkout, env={**env, "GIT_TERMINAL_PROMPT": "0"})
    run("git", "checkout", "--detach", "FETCH_HEAD", cwd=checkout)
    assert run("git", "rev-parse", "HEAD", cwd=checkout) == UPSTREAM
    config(work / "public.config")
    feed = work / "feed"
    feed.mkdir()
    projects = ["core/Aster.Core", "persistence/Aster.Persistence.SqliteJson", "integrations/Aster.Elsa"]
    if business_pilot:
        projects.append("persistence/Aster.Persistence.SqlServerJson")
    for project in projects:
        run("dotnet", "pack", checkout / "src" / project, "-c", "Release", "-o", feed,
            f"-p:CustomAfterMicrosoftCommonTargets={Path(__file__).with_name('Aster.Elsa.targets').resolve()}",
            f"-p:RestoreConfigFile={work / 'public.config'}", f"-p:Version={VERSION}", "-p:ContinuousIntegrationBuild=true", env=env)
    config(work / "consumer.config", feed)
    package = feed / f"Aster.Core.{VERSION}.nupkg"
    with ZipFile(package) as archive:
        manifest = ET.fromstring(archive.read("Aster.Core.nuspec"))
        assert manifest.find(".//{*}repository").get("commit") == UPSTREAM
        assert manifest.find(".//{*}version").text == VERSION
        assert not any(e.get("id", "").lower().startswith("elsa") for e in manifest.iter())
    return package


def build_base(work, name, registry, platform, env, images, *, business_pilot=False):
    assembly = "Custom" if name == "Custom" else "WorkflowHost"
    output = work / (name + "-publish")
    run("dotnet", "publish", work / "consumer" / name, "-c", "Release", "-r", platform.replace("/", "-").replace("amd64", "x64"),
        "--self-contained", "false", "-o", output, "-p:UseAppHost=false", f"-p:RestoreConfigFile={work / 'consumer.config'}",
        f"-p:BusinessPilot={str(business_pilot).lower()}", env=env)
    graph = json.loads((output / (assembly + ".deps.json")).read_text())["libraries"]
    assert f"Aster.Core/{VERSION}" in graph and f"Aster.Persistence.SqliteJson/{VERSION}" in graph
    for package_id in ("CShells", "CShells.Abstractions", "CShells.AspNetCore", "CShells.AspNetCore.Abstractions"):
        assert f"{package_id}/0.0.36" in graph
    if name == "Custom":
        assert not any(key.startswith(("Elsa/", "Elsa.", "Aster.Elsa/")) for key in graph)
    else:
        assert all(key in graph for key in ["Elsa/3.9.0", "Elsa.Workflows.Runtime/3.9.0", f"Aster.Elsa/{VERSION}"])
    (output / "Dockerfile").write_text(f"""FROM {BASE}
WORKDIR /app
COPY . .
LABEL io.valenceworks.image-profile.contract="1" io.valenceworks.image-profile.deps="/app/{assembly}.deps.json" io.valenceworks.image-profile.tfm="net10.0"
RUN mkdir -p /data && chown app:app /data
USER app
ENV ASPNETCORE_URLS=http://+:8080
HEALTHCHECK --interval=2s --timeout=4s --retries=8 CMD ["dotnet","{assembly}.dll","--health"]
ENTRYPOINT ["dotnet","{assembly}.dll"]
""")
    tag = f"{registry}/proof/{name.lower()}:candidate"
    images.append(tag)
    run("docker", "build", "--platform", platform, "-t", tag, output)
    run("docker", "push", tag)
    reference = json.loads(run("docker", "image", "inspect", tag))[0]["RepoDigests"][0]
    packages = {key.lower() for key, metadata in graph.items() if metadata["type"] == "package"}
    return reference, packages


def build_profile(work, reference, platform, package, sha512, profile, env, images):
    org, project, upload, plan, build = (uuid4() for _ in range(5))
    area = work / "jobs" / org.hex / project.hex
    (area / "packages").mkdir(parents=True)
    shutil.copyfile(package, area / "packages" / (upload.hex + ".nupkg"))
    data = {"organizationId": str(org), "projectId": str(project), "packageId": str(upload), "nuGetId": "aster.core", "version": VERSION,
            "sha512": sha512, "baseImage": reference, "platform": platform, "shellSettings": json.dumps(profile)}
    candidate = "nuplane-local/candidate:" + build.hex
    images.append(candidate)
    for operation, kind, parent in [(plan, 0, None), (build, 1, str(plan))]:
        request = area / (operation.hex + ".json")
        request.write_text(json.dumps({**data, "operationId": str(operation), "kind": kind, "parentId": parent}))
        operation_path = area / "jobs" / operation.hex
        try:
            run("dotnet", RUNNER, "--execute-job", work / "jobs", request, env=env)
        except RuntimeError as error:
            record = operation_path / "result.json"
            if record.exists():
                raise RuntimeError(record.read_text()) from error
            raise
    reviewed = json.loads((area / "jobs" / plan.hex / "context" / "shells.json").read_text())
    assert reviewed == profile
    lock = json.loads((area / "jobs" / plan.hex / "recipe.lock.json").read_text())
    root = next(entry for entry in lock["targets"][0]["packages"] if entry["id"].lower() == "aster.core")
    assert root["version"] == VERSION and root["sha512"] == sha512
    built = json.loads((area / "jobs" / build.hex / "result.json").read_text())["result"]["image"]
    # A runner without a registry leaves only the archive, because every build would stay in Docker otherwise.
    assert not run("docker", "image", "ls", "--quiet", candidate).strip()
    archive = area / "jobs" / build.hex / "verified-image.tar"
    run("docker", "load", "--input", archive)
    assert json.loads(run("docker", "inspect", candidate))[0]["Id"] == built
    return {"image": built, "candidate": candidate, "base": reference, "package": root,
            "planId": str(plan), "buildId": str(build), "projectId": str(project),
            "archive": archive}


def shell_profile(tenant, channel, path, **configuration):
    # The HTTP checks use the literal path, so the built host must resolve the reviewed reference.
    shell = {"Values": {"Route": path}, "Features": {"Capability": True},
             "Configuration": {"WebRouting": {"Path": "$value:Route"},
                               "Capability": {"Tenant": tenant, "Channel": channel}, **configuration}}
    return {"CShells": {"Shells": {"Consumer": shell}}}


def image(work, name, tenant, channel, registry, platform, package, sha512, env, images):
    reference, _ = build_base(work, name, registry, platform, env, images)
    result = build_profile(work, reference, platform, package, sha512, shell_profile(tenant, channel, "site"), env, images)
    return {**{key:result[key] for key in ("image", "base", "package")},
            "tenant": tenant, "channel": channel, "elsa": name == "Elsa"}


def http(url, method="GET", token=None, body=None, expected=200):
    req = Request(url, method=method, data=json.dumps(body).encode() if body is not None else None)
    if token:
        req.add_header("Authorization", "Bearer " + token)
    req.add_header("Content-Type", "application/json")
    try:
        with urlopen(req, timeout=8) as response:
            status, data = response.status, response.read()
    except HTTPError as error:
        status, data = error.code, error.read()
    if status != expected:
        raise AssertionError(f"{method} {url} returned {status}, expected {expected}")
    return json.loads(data) if data else None


def start(image, data, token, containers, *, path="site"):
    container = run("docker", "run", "-d", "-p", "127.0.0.1::8080", "--user", f"{os.getuid()}:{os.getgid()}",
                    "-e", "HOME=/tmp", "-e", "PROOF_TOKEN", "--mount", f"type=bind,source={data},target=/data", image,
                    env={**os.environ, "PROOF_TOKEN": token})
    containers.append(container)
    origin = "http://" + run("docker", "port", container, "8080/tcp")
    for _ in range(100):
        try:
            http(origin + "/health/ready")
            return container, origin + "/" + path + "/resources"
        except (URLError, AssertionError, TimeoutError, ConnectionError):
            time.sleep(.25)
    raise RuntimeError(run("docker", "logs", "--tail", "30", container))


def qualify(work, env, containers, images):
    platform = run("docker", "version", "--format", "{{.Server.Os}}/{{.Server.Arch}}")
    if platform not in ("linux/amd64", "linux/arm64"):
        raise ValueError(f"Unsupported Docker platform {platform}")
    started = time.monotonic()
    package = pack(work, env)
    sha512 = base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode()
    print(f"Packed Aster.Core {VERSION} from {UPSTREAM}", flush=True)
    shutil.copytree(Path(__file__).parent, work / "consumer", ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
    run("dotnet", "build", ROOT / "src/Runner", f"-p:RestoreConfigFile={work / 'public.config'}", env=env)
    registry = run("docker", "run", "-d", "-p", "127.0.0.1::5000", REGISTRY)
    containers.append(registry)
    address = run("docker", "port", registry, "5000/tcp")
    hosts = [image(work, name, tenant, channel, address, platform, package, sha512, env, images)
             for name, tenant, channel in [("Custom", "pilot", "live"), ("Elsa", "workflow", "published")]]
    assert hosts[0]["image"] != hosts[1]["image"]
    print("Both Packboat plan/build operations produced independently verified images.", flush=True)
    data = work / "data"
    data.mkdir()
    with sqlite3.connect(data / "resources.db") as db:
        db.execute("CREATE TABLE resource_definitions(definition_id TEXT NOT NULL, version INTEGER NOT NULL, id TEXT NOT NULL, payload TEXT NOT NULL, PRIMARY KEY(definition_id,version))")
        legacy = json.dumps({"definitionId": "PreTenant", "id": "preserved", "version": 1, "aspectDefinitions": {}})
        db.execute("INSERT INTO resource_definitions VALUES ('PreTenant',1,'preserved',?)", (legacy,))
    tokens = [secrets.token_urlsafe(32), secrets.token_urlsafe(32)]
    live = [start(host["image"], data, token, containers) for host, token in zip(hosts, tokens)]
    for index, (host, token, (_container, base)) in enumerate(zip(hosts, tokens, live)):
        receipt = http(base + "/package", token=token)
        assert receipt["sha512"] == sha512 and receipt["packagedAssembly"] == receipt["loadedAssembly"]
        host["loadedAssemblySha256"] = receipt["loadedAssembly"]
        http(base + "/notice", "PUT", None, {"value": "denied"}, 401)
        http(base + "/notice", "PUT", tokens[1-index], {"value": "wrong host token"}, 401)
        http(base + "/notice", token=token, expected=404)
        for version in [1, 2]:
            result = http(base + "/notice", "PUT", token, {"value": host["tenant"] + str(version)})
            assert result["version"] == version and result["resourceId"] == "notice"
            assert bool(result["workflowId"]) == host["elsa"]
            if result["workflowId"]:
                host["workflowInstance"] = result["workflowId"]
    assert hosts[0]["loadedAssemblySha256"] == hosts[1]["loadedAssemblySha256"]
    for host, token, (old, _url) in zip(hosts, tokens, live):
        run("docker", "rm", "-f", old)
        containers.remove(old)
        _container, url = start(host["image"], data, token, containers)
        current = http(url + "/notice", token=token)
        assert (current["tenant"], current["channel"], current["version"]) == (host["tenant"], host["channel"], 2)
        assert current["aspects"]["Message"]["text"] == host["tenant"] + "2"
    with sqlite3.connect(data / "resources.db") as db:
        assert db.execute("SELECT tenant_id,id,payload FROM resource_definitions WHERE definition_id='PreTenant'").fetchall() == [("default", "preserved", legacy)]
        assert db.execute("SELECT tenant_id,COUNT(*) FROM resource_versions WHERE resource_id='notice' GROUP BY tenant_id ORDER BY tenant_id").fetchall() == [("pilot", 2), ("workflow", 2)]
    print(json.dumps({"source": UPSTREAM, "platform": platform, "elapsedSeconds": round(time.monotonic() - started), "hosts": hosts}, indent=2))


if __name__ == "__main__":
    containers, images = [], []
    with tempfile.TemporaryDirectory(prefix="packboat-capability-") as directory:
        work = Path(directory).resolve()
        env = {**os.environ, "NUGET_PACKAGES": str(work / "packages"), "DOTNET_CLI_HOME": str(work / "dotnet")}
        try:
            qualify(work, env, containers, images)
        finally:
            for container in reversed(containers):
                subprocess.run(["docker", "rm", "-fv", container], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for tag in reversed(images):
                subprocess.run(["docker", "image", "rm", tag], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
