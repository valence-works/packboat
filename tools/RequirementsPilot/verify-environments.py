"""Exercise both pilot servers, or verify a Staging switch without restarting either."""
import json
from pathlib import Path
import sys
import uuid

_, acs, artifacts, organization, project, build, *args = sys.argv
sys.path.insert(0, str(Path(acs).resolve() / "conformance/essentials-postgresql"))
import qualify as witness
from qualify import check, docker, sql

scope = ".".join(uuid.UUID(value).hex for value in (organization, project, build))
root = Path(artifacts) / uuid.UUID(organization).hex / uuid.UUID(project).hex
folder = root / "application-bindings" / uuid.UUID(build).hex
receipt = json.loads((root / "preset-builds" / folder.name / "release.json").read_bytes())
release = receipt["release"]
check(release["buildId"] == str(uuid.UUID(build)), "Release build mismatch")
image, = release["images"]
pin = json.loads(Path(__file__).with_name("approved-rivetline.json").read_bytes())
check(image["reference"].endswith("@" + pin["imageDigest"]), "Unexpected pilot image")


def inspect(host):
    data, = json.loads(docker("inspect", host))
    check(data["Config"]["Image"] == image["reference"] and
          data["ImageManifestDescriptor"]["digest"] == pin["imageDigest"], "Runtime image mismatch")
    return data


def target(directory):
    placement = json.loads((directory / "placement.json").read_bytes())
    owner = scope if directory == folder else scope + "." + uuid.UUID(placement["id"]).hex
    host, = docker("ps", "--no-trunc", "--filter", "label=packboat.application=" + owner, "-q").splitlines()
    info = inspect(host)
    binding = json.loads(info["Config"]["Labels"]["packboat.binding"])
    check(binding["environment"] == placement["environmentName"] and binding["connection"] == "primary"
          and sorted(binding["consumers"]) == sorted(pin["consumers"]), "Unexpected environment or consumers")
    grant = json.loads((directory / ("grant-" + uuid.UUID(binding["id"]).hex + ".json")).read_bytes())
    store, = grant["stores"]
    engine, = grant["targets"]
    check(store["database"] == binding["name"] and store["scope"]["environment"] == placement["environmentId"]
          and engine["placement"] == placement["id"] and engine["bootstrapEmptyStores"]
          and engine["networkId"] in [v["NetworkID"] for v in info["NetworkSettings"]["Networks"].values()],
          "Deployment and local grant differ")
    admin, = [v for file in (directory / "access").glob("*/*.json")
              for k, v in json.loads(file.read_bytes()).items() if k.endswith("__SeedAdminPassword")]
    return dict(host=host, pg=store["containerId"], db=binding["name"], admin=admin, name=binding["environment"],
                network=engine["networkId"], access=store["identity"]["secretReference"]["id"])


def connect(env):
    witness.host, witness.pg = env["host"], env["pg"]
    witness.wait_ready()
    witness.login(env["admin"])


def verify(env, other):
    connect(env)
    witness.verify_readback(env["result"])
    verify_store(env["db"], env["result"], other["result"])


def verify_store(db, record, foreign):
    actors = sql('select "Reference" from "FoundationActorList"', db).splitlines()
    outputs = sql('select "Reference" from "FoundationWorkflowTerminalOutputs"', db).splitlines()
    decisions = sql("""select "Id", "OwnerId", "Json"::jsonb->'artifact'->>'contentHash'
                       from elsa_decisions where "Kind"='version'""", db).splitlines()
    for key in ("writeLine", "approval"):
        check(record[key]["execution"] in actors and foreign[key]["execution"] not in actors, "Execution isolation failed")
    check(record["approval"]["execution"] in outputs and foreign["approval"]["execution"] not in outputs,
          "Approval output isolation failed")
    check("|".join((record["version"], record["asset"], record["contentHash"])) in decisions and
          not any(foreign["asset"] in row for row in decisions), "Decision isolation failed")


dev = target(folder)
stage, = [target(path.parent) for path in (folder / "placements").glob("*/placement.json")
          if json.loads(path.read_bytes())["environmentName"] == "Staging"]
check(dev["name"] == "Development" and all(dev[key] != stage[key] for key in ("pg", "network", "access", "host")),
      "Expected two independent pilot deployments")

def verify_switch(mode, baseline, *observations):
    check(mode in ("--change", "--restore", "--recovered") and
          len(observations) == (0 if mode == "--change" else 1), "Expected a baseline and, after change, its observation")
    before = json.loads(Path(baseline).read_bytes())
    original = before["environments"]["Staging"]
    dev["result"] = before["environments"]["Development"]
    check(before["release"] == receipt["reference"] and before["image"] == image["reference"] and
          dev["result"]["database"] == dev["db"], "Wrong release or Development binding")
    verify(dev, stage | {"result": original})
    connect(stage)
    if mode == "--change":
        check(stage["db"] != original["database"], "Change Staging before running the witness")
        alternate = dict(database=stage["db"], **witness.exercise())
    else:
        observed = json.loads(Path(observations[0]).read_bytes())
        check(observed["release"] == receipt["reference"], "Observation from another release")
        alternate = observed["alternate"]
    stage["result"] = original if mode == "--restore" else alternate
    check(stage["db"] == stage["result"]["database"], "Unexpected active Staging database")
    witness.verify_readback(stage["result"])
    for record, other in ((original, alternate), (alternate, original)):
        verify_store(record["database"], record, other)
        verify_store(record["database"], record, dev["result"])
    verify(dev, stage | {"result": alternate})
    print(json.dumps(dict(release=receipt["reference"], image=image["reference"], alternate=alternate,
                          active=stage["db"], development=dev["db"], isolated=True), indent=2))


try:
    if args:
        verify_switch(*args)
        sys.exit(0)
    for env in (dev, stage):
        connect(env)
        env["result"] = witness.exercise()
        print(env["name"], env["db"], env["result"]["result"], file=sys.stderr, flush=True)
    for env, other in ((stage, dev), (dev, stage)):
        verify(env, other)
        started = inspect(other["host"])["State"]["StartedAt"]
        docker("restart", "-t", "20", env["host"])
        verify(other, env)
        verify(env, other)
        check(inspect(other["host"])["State"]["StartedAt"] == started, "Other server restarted")
        inspect(env["host"])
        print(env["name"], "restart and isolated readback passed", file=sys.stderr, flush=True)
    print(json.dumps(dict(buildId=release["buildId"], preset=release["preset"], capabilities=release["capabilities"],
                          release=receipt["reference"], image=image["reference"], evidence=release["evidence"],
                          isolatedAfterRestarts=True, environments={e["name"]: dict(database=e["db"], **e["result"])
                                                                   for e in (dev, stage)}), indent=2))
finally:
    for env in (dev, stage):
        docker("exec", env["host"], "rm", "-f", "/tmp/acs-cookies", required=False)
