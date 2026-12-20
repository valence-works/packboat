"""Change one explicit binding on a disposable Packboat placement."""
import sys
from pathlib import Path
import hashlib
import json
import subprocess
import prove as pilot
from prove import HERE, check, data, docker, invoke, uid, witness, write


def running(container):
    state = docker("inspect", "-f", "{{.State.Running}} {{.State.StartedAt}} {{.ImageManifestDescriptor.Digest}}", container)
    check(state.startswith("true "), "Active deployment stopped")
    return state


def prove():
    pilot.provision("Development", invoke("engine"))
    env = pilot.environments[0]
    witness.pg, witness.host = env["pg"], env["host"]
    primary = env["db"]
    target, default, store = data["targets"][0], data["assignments"][0], data["stores"][0]
    original, next_db = "decisions_current", "decisions_next"
    witness.sql("CREATE DATABASE " + original, primary)

    def add_store(database):
        identity = dict(store["identity"], id=uid(), resourceId=uid())
        data["stores"].append(dict(store, identity=identity, database=database))
        return identity["id"]

    first, second = add_store(original), add_store(next_db)
    binding = dict(default, slot="secondary-persistence", placement=target["placement"], id=uid(), connectionId=first)
    data["assignments"].append(binding)
    authority = write(pilot.work / "authority.json", data)
    manifest = Path(sys.argv[3]) if len(sys.argv) == 4 else HERE / "split-requirements.json"
    args = [manifest, env["placement"], authority, env["review"]]
    invoke("review", *args)
    initial = json.loads(invoke("apply", *args))
    active = initial["container"]
    # Reattaching this anonymous volume by name changes Docker's removal semantics.
    env["volume"] = docker("inspect", "-f", '{{range .Mounts}}{{if eq .Destination "/app/data"}}{{.Name}}{{end}}{{end}}', active)
    check(len(env["volume"]) == 64, "Missing disposable data volume")
    env["candidates"] = ["acs55-" + initial["launch"].replace("-", "")]
    witness.wait_ready()
    witness.login(env["admin"])
    before = witness.exercise()
    before["migrations"] = witness.verify_rows(before, primary, original)
    print("Initial workflow and decision verified", flush=True)

    target.update(bootstrapEmptyStores=False, revision=2)
    binding.update(connectionId=second, revision=2)
    write(authority, data)
    args.append(active)
    invoke("review-change", *args)
    prior = running(active)
    reviewed = env["review"].read_text()
    binding["revision"] += 1
    write(authority, data)
    invoke("apply-change", *args, refused=True)
    invoke("review-change", *args)
    revised_assignment = env["review"].read_text()
    check(revised_assignment != reviewed, "Stale and current assignments reviewed identically")
    # A valid replacement access revision with identical values must still invalidate the old review.
    next_store = data["stores"][-1]
    ref = next_store["identity"]["secretReference"]
    folder = pilot.work / "access" / ref["id"].replace("-", "")
    revised = folder / (hashlib.sha256(b"2").hexdigest() + ".json")
    revised.write_bytes((folder / (hashlib.sha256(b"1").hexdigest() + ".json")).read_bytes())
    revised.chmod(0o600)
    changed_identity = dict(next_store["identity"], secretReference=dict(ref, revision="2"))
    write(authority, dict(data, stores=[*data["stores"][:-1], dict(next_store, identity=changed_identity)]))
    invoke("review-change", *args[:3], pilot.work / "revised.json", active)
    invoke("apply-change", *args, refused=True)
    default["revision"] += 1
    write(authority, data)
    invoke("review-change", *args, refused=True)
    default["revision"] -= 1
    data["assignments"].remove(binding)
    write(authority, data)
    invoke("review-change", *args, refused=True)
    data["assignments"].append(binding)
    binding["revision"] += 1
    write(authority, data)
    invoke("review-change", *args)
    failure_review = env["review"].read_text()
    check(running(active) == prior, "Refusal interrupted the app")
    witness.verify_readback(before)
    print("Stale review, changed primary and absent override refused before stop", flush=True)

    # The new database is deliberately unavailable. Require an actual failed connection and restart.
    rollback = json.loads(invoke("apply-change", *args, recovered=True))
    check(rollback["recovered"]["container"] == active and running(active) != prior and
          rollback["recovered"]["started"] != json.loads(failure_review)["active"]["started"] and
          rollback["imageDigest"] == initial["imageDigest"], "Original was not restarted")
    logs = subprocess.check_output(["docker", "logs", witness.pg], stderr=subprocess.STDOUT, text=True)
    check(f'database "{next_db}" does not exist' in logs, "No failed connection to the unavailable target")
    check(not docker("inspect", "-f", "{{.Id}}", rollback["candidate"], required=False), "Failed candidate remains")
    witness.login(env["admin"])
    witness.verify_readback(before)
    witness.verify_rows(before, primary, original)
    restored = running(active)
    invoke("apply-change", *args, refused=True)
    check(running(active) == restored, "Replayed pre-recovery review")
    print("Original recovered and pre-recovery review refused", flush=True)

    # Fixture-only preparation while no clients write. Packboat never copies application data.
    witness.sql("CREATE DATABASE " + next_db, primary)
    docker("exec", witness.pg, "bash", "-o", "pipefail", "-ec",
           f"pg_dump -U postgres {original} | psql -X -v ON_ERROR_STOP=1 -U postgres -d {next_db}")
    witness.verify_rows(before, primary, next_db)
    binding["revision"] += 1
    write(authority, data)
    invoke("review-change", *args)
    changed = json.loads(invoke("apply-change", *args))
    witness.host = changed["container"]
    check(all(initial[k] == changed[k] for k in ("imageDigest", "imageIndex", "manifestSha256", "planDigest",
              "environmentId", "placementId", "connectionId", "resourceId", "connectionRevision")), "Default or image changed")
    check(changed["previous"] == rollback["recovered"], "Fresh review did not use recovered deployment")
    check(initial["secondary"]["connection"]["id"] == first and changed["secondary"]["connection"]["id"] == second,
          "Explicit assignment did not change")
    witness.login(env["admin"])
    witness.verify_readback(before)
    print("Switched Decisions, original data readable", flush=True)
    after = witness.exercise()
    witness.verify_readback(after)
    witness.verify_rows(before, primary, original)
    rows = witness.sql('select "Id" from elsa_decisions', next_db).splitlines()
    check(after["version"] in rows and before["version"] in rows, "Missing decision versions")
    check(after["asset"] not in witness.sql('select "Id" from elsa_decisions', original).splitlines(),
          "New decision reached previous store")
    actors = witness.sql('select "Reference" from "FoundationActorList"', primary).splitlines()
    executions = {r[k]["execution"] for r in (before, after) for k in ("writeLine", "approval")}
    check(len(executions) == 4 and executions.issubset(actors), "Workflow history missing from primary")
    current = running(witness.host)
    invoke("apply-change", *args, refused=True)
    check(running(witness.host) == current, "Superseded review interrupted the app")
    docker("restart", "-t", "20", witness.host)
    witness.wait_ready()
    witness.login(env["admin"])
    for record in before, after:
        witness.verify_readback(record)
    receipt = dict(initial=initial, before=before, rollback=rollback, changed=changed, after=after,
                   primary=primary, decisions=[original, next_db], restartedReadback=True,
                   unavailableDatabaseObserved=True, recoveredReadback=True, staleReviewKeptRunning=True,
                   workflowExecutionsOnPrimary=len(executions),
                   newDecisionOnlyOnNext=True,
                   refused=["stale-secondary", "stale-access-revision", "changed-primary", "missing-explicit", "pre-recovery", "superseded"])
    public = (json.dumps(receipt) + reviewed + revised_assignment + failure_review +
              env["review"].read_text() + (pilot.work / "revised.json").read_text())
    for file in (pilot.work / "access").glob("*/*.json"):
        for key, value in json.loads(file.read_bytes()).items():
            if key != "username":
                check(value not in public, "Credential found in review or receipt")
    return receipt


if __name__ == "__main__":
    pilot.run(prove)
    print("Reconfiguration and restart readback passed")
