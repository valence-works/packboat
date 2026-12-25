"""Provision disposable stores. Packboat reviews, binds and launches both application containers."""
import base64
import hashlib
import json
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile
import time
import uuid

sys.path.insert(0, str(Path(sys.argv[1]).resolve() / "conformance/essentials-postgresql"))
import qualify as witness
from qualify import check, docker, IDENTITY, PG

HERE = Path(__file__).resolve().parent
MANIFEST = Path(sys.argv[3]) if __name__ == "__main__" and len(sys.argv) == 4 else HERE / "application-requirements.json"
PILOT = HERE / "bin/Release/net10.0/Packboat.RequirementsPilot.dll"
org = str(uuid.uuid4())
token = secrets.token_hex(32)
environments = []
data = dict(schemaVersion=1, targets=[], stores=[], assignments=[])


def uid():
    return str(uuid.uuid4())


def write(file, value):
    file.write_text(json.dumps(value))
    file.chmod(0o600)
    return file


def access(value):
    ref = dict(id=uid(), revision="1")
    folder = work / "access" / ref["id"].replace("-", "")
    folder.mkdir(parents=True)
    file = write(folder / (hashlib.sha256(b"1").hexdigest() + ".json"), value)
    return dict(reference=ref, sha256="sha256:" + hashlib.sha256(file.read_bytes()).hexdigest())


def invoke(action, *args, refused=False, recovered=False):
    result = subprocess.run(["dotnet", PILOT, action, org, *args], text=True, capture_output=True,
                            env={**os.environ, "PACKBOAT_PILOT_TOKEN": token}, timeout=230)
    check(result.returncode == (2 if refused else 3 if recovered else 0), f"Unexpected Packboat {action} result ({result.returncode})")
    return result.stdout.strip()


def provision(name, engine, ids=None, *, database=None):
    placement, environment = ids or (uid(), uid())
    scope = dict(organization=org, environment=environment)
    prefix = "acs54-" + placement.replace("-", "")
    label = "io.packboat.workbench-qualification=" + org + "/" + placement
    pg = prefix + "-db"
    db = database or name.lower() + "_approval"
    subnet = os.environ.get("PACKBOAT_PILOT_SUBNET_" + name.upper())
    network = docker("network", "create", "--internal", "--label", label,
                     *(["--subnet", subnet] if subnet else []), prefix)
    record = dict(host=prefix, pg=pg, network=network, db=db, admin="Aa9!" + secrets.token_hex(24))
    environments.append(record)
    password = secrets.token_hex(24)
    container = docker("run", "-d", "--pull=never", "--name", pg, "--network", network, "--label", label,
                       "--tmpfs", "/var/lib/postgresql/data", "-e", "POSTGRES_PASSWORD", "-e", "POSTGRES_DB", PG,
                       env={"POSTGRES_PASSWORD": password, "POSTGRES_DB": db})
    for _ in range(60):
        if "accepting" in docker("exec", pg, "pg_isready", "-h", "127.0.0.1", "-d", db, "-U", "postgres", required=False):
            break
        time.sleep(0.5)
    else:
        raise RuntimeError("PostgreSQL unavailable")
    key = subprocess.check_output(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt",
                                   "rsa_keygen_bits:2048"], stderr=subprocess.DEVNULL)
    der = subprocess.check_output(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"], input=key)
    settings = access({
        IDENTITY + "OpenIddict__SigningKey": base64.b64encode(der).decode(),
        IDENTITY + "OpenIddict__EncryptionKey": base64.b64encode(secrets.token_bytes(32)).decode(),
        IDENTITY + "AspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": record["admin"]})
    login = access(dict(username="postgres", password=password))
    identity = dict(id=uid(), revision=1, resourceId=uid(), resourceRevision=1, secretReference=login["reference"])
    data["targets"].append(dict(scope=scope, placement=placement, engine=engine, revision=1,
                                networkId=network, bootstrapEmptyStores=True, hostSettings=settings))
    data["stores"].append(dict(scope=scope, identity=identity, host=pg, containerId=container, port=5432,
                               database=db, accessSha256=login["sha256"]))
    data["assignments"].append(dict(scope=scope, placement=None, slot="primary-persistence", id=uid(),
                                    revision=1, connectionId=identity["id"]))
    record["placement"] = write(work / (name + ".json"),
        dict(id=placement, environmentId=environment, revision=1, environmentRevision=1,
             environmentName=name, serviceName="Purchase approvals", engine=engine))
    record["review"] = work / (name + ".review.json")


def prove():
    engine = invoke("engine")
    for name in ("Development", "Staging"):
        provision(name, engine)
    dev, stage = environments
    authority = write(work / "authority.json", data)
    for env in environments:
        env["args"] = [MANIFEST, env["placement"], authority, env["review"]]
        invoke("review", *env["args"])
    print("Both placements reviewed", flush=True)

    # Refusals must leave both stores empty and both placements free.
    first, second = data["assignments"]
    write(authority, dict(data, assignments=[second]))
    invoke("review", *dev["args"], refused=True)
    invalid = dict(first, id=uid(), placement=data["targets"][0]["placement"], connectionId=second["connectionId"])
    write(authority, dict(data, assignments=[first, second, invalid]))
    invoke("review", *dev["args"], refused=True)
    first["revision"] += 1
    write(authority, data)
    invoke("apply", *dev["args"], refused=True)
    first["revision"] -= 1
    write(authority, data)
    invoke("apply", *stage["args"][:-1], dev["review"], refused=True)
    for key in ["target", "role", "consumer", "plan", "mapping", "physical"]:
        bad = json.loads(MANIFEST.read_bytes())
        if key == "target":
            bad["targets"][0]["imageDigest"] = "sha256:" + "a" * 64
        elif key == "role":
            bad["requirements"][0]["role"] = "read-only"
        elif key == "plan":
            bad["planDigest"] = "sha256:" + "0" * 64
        elif key == "mapping":
            bad["mapping"]["revision"] = "unapproved"
        elif key == "physical":
            bad["connections"][0]["connectionString"] = "invalid"
        else:
            bad["requirements"].pop()
        invoke("review", write(work / "invalid.json", bad), *dev["args"][1:], refused=True)
    for env, assignment in zip(environments, data["assignments"]):
        check(not docker("container", "inspect", "-f", "{{.Id}}", env["host"], required=False), "Unexpected launch")
        env["launch"] = json.loads(invoke("apply", *env["args"]))
        check(env["launch"]["manifestSha256"] == "sha256:" + hashlib.sha256(MANIFEST.read_bytes()).hexdigest() and
              env["launch"]["imageDigest"] == json.loads(MANIFEST.read_bytes())["targets"][0]["imageDigest"],
              "The imported manifest or image changed")
        check(env["launch"]["connectionId"] == assignment["connectionId"],
              "Wrong environment assignment")
        print("Packboat launched", env["launch"]["environment"], flush=True)

    verify_deployments()
    receipt = dict(postgresImage=PG, isolatedStores=True, restartReadback=True,
                refused=["missing-default", "foreign-explicit", "stale-assignment", "wrong-placement",
                         "changed-image", "read-only", "missing-consumer", "changed-plan", "changed-mapping", "physical-value"],
                deployments=[dict(**e["launch"], database=e["db"], runtime=e["result"]) for e in environments])
    public = json.dumps(receipt) + "".join(e["review"].read_text() for e in environments)
    for file in (work / "access").glob("*/*.json"):
        for key, value in json.loads(file.read_bytes()).items():
            if key != "username":
                check(value not in public, "Credential found in review or receipt")
    return receipt


def verify_deployments():
    dev, stage = environments
    check(dev["launch"]["resourceId"] != stage["launch"]["resourceId"] and
          dev["launch"]["connectionId"] != stage["launch"]["connectionId"], "Duplicate physical assignment")
    for env in environments:
        witness.host, witness.pg = env["host"], env["pg"]
        witness.wait_ready()
        witness.login(env["admin"])
        record = witness.exercise()
        record["migrations"] = witness.verify_rows(record, env["db"], env["db"])
        env["result"] = record
        print("Verified", env["db"], record["result"], flush=True, file=sys.stderr)
    check(dev["launch"]["imageDigest"] == stage["launch"]["imageDigest"] and
          dev["launch"]["manifestSha256"] == stage["launch"]["manifestSha256"], "Image or manifest changed")
    for env, other in [(dev, stage), (stage, dev)]:
        witness.host, witness.pg = env["host"], env["pg"]
        check(witness.sql("select current_database()", env["db"]) == env["db"], "Wrong database")
        actors = witness.sql('select "Reference" from "FoundationActorList"', env["db"]).splitlines()
        assets = witness.sql('select "Id" from elsa_decisions', env["db"]).splitlines()
        check(all(other["result"][x]["execution"] not in actors for x in ["writeLine", "approval"]) and
              other["result"]["asset"] not in assets, "Environment data crossed stores")
        docker("restart", "-t", "20", env["host"])
        witness.wait_ready()
        witness.login(env["admin"])
        witness.verify_readback(env["result"])


def run(proof, *, save=True):
    global work
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        try:
            receipt = proof()
            if save and len(sys.argv) > 2:
                Path(sys.argv[2]).write_text(json.dumps(receipt, indent=2) + "\n")
        finally:
            for env in environments:
                for name in [*env.get("candidates", []), env["host"], env["pg"]]:
                    docker("rm", "-f", "-v", name, required=False)
                docker("network", "rm", env["network"])
                if env.get("volume") and docker("volume", "inspect", env["volume"], required=False):
                    docker("volume", "rm", env["volume"])


if __name__ == "__main__":
    run(prove)
    print("Both placements retained their own results after restart")
