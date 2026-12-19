"""Local operator fixture. Browser actions are performed by tests/connection-change.mjs."""
import json
import os
from pathlib import Path
import shutil
import sys
import prove as pilot
from prove import HERE, check, data, docker, invoke, uid, witness, write
from reconfigure import running


def fixture():
    root, pilot.org, placement, environment = sys.argv[2:]
    pilot.token = os.environ["PACKBOAT_PILOT_TOKEN"]
    folder = Path(root) / pilot.org.replace("-", "") / placement.replace("-", "")
    folder.mkdir(mode=0o700, parents=True)
    pilot.work = folder
    pilot.provision("Development", invoke("engine"), (placement, environment))
    env = pilot.environments[0]
    witness.pg, witness.host = env["pg"], env["host"]
    primary = env["db"]
    current, proposed = "decisions_current", "decisions_next"
    witness.sql("CREATE DATABASE " + current, primary)
    target, default, store = data["targets"][0], data["assignments"][0], data["stores"][0]
    for name in (current, proposed):
        identity = dict(store["identity"], id=uid(), resourceId=uid())
        data["stores"].append(dict(store, identity=identity, database=name))
    binding = dict(default, slot="secondary-persistence", placement=placement, id=uid(),
                   connectionId=data["stores"][1]["identity"]["id"])
    data["assignments"].append(binding)
    authority = write(folder / "authority.json", data)
    manifest = folder / "split-requirements.json"
    shutil.copyfile(HERE / manifest.name, manifest)
    env["placement"].rename(folder / "placement.json")
    args = [manifest, folder / "placement.json", authority, env["review"]]
    invoke("review", *args)
    initial = json.loads(invoke("apply", *args))
    active = initial["container"]
    env["candidates"] = ["acs55-" + initial["launch"].replace("-", "")]
    env["volume"] = docker("inspect", "-f", '{{range .Mounts}}{{if eq .Destination "/app/data"}}{{.Name}}{{end}}{{end}}', active)
    witness.wait_ready()
    witness.login(env["admin"])
    before = witness.exercise()
    witness.verify_rows(before, primary, current)
    prior = running(active)
    target.update(bootstrapEmptyStores=False, revision=2)
    binding.update(connectionId=data["stores"][2]["identity"]["id"], revision=2)
    write(authority, data)
    write(folder / "current.json", initial)
    print("ready", flush=True)
    for line in sys.stdin:
        step = line.strip()
        if step == "drift":
            binding["revision"] += 1
            write(authority, data)
        elif step == "unchanged":
            check(running(active) == prior, "Stale review interrupted the app")
            witness.verify_readback(before)
        elif step == "prepare":
            check(running(active) != prior, "Recovery did not restart original")
            witness.login(env["admin"])
            witness.verify_readback(before)
            witness.verify_rows(before, primary, current)
            witness.sql("CREATE DATABASE " + proposed, primary)
            docker("exec", witness.pg, "bash", "-o", "pipefail", "-ec",
                   f"pg_dump -U postgres {current} | psql -X -v ON_ERROR_STOP=1 -U postgres -d {proposed}")
            binding["revision"] += 1
            write(authority, data)
        elif step == "verify":
            changed = json.loads((folder / "current.json").read_bytes())
            check(all(initial[k] == changed[k] for k in ("imageDigest", "imageIndex", "manifestSha256", "connectionId",
                  "resourceId", "connectionRevision")), "Image or primary drift")
            witness.host = changed["container"]
            witness.login(env["admin"])
            witness.verify_readback(before)
            after = witness.exercise()
            witness.verify_readback(after)
            witness.verify_rows(before, primary, current)
            rows = witness.sql('select "Id" from elsa_decisions', proposed).splitlines()
            check(after["version"] in rows and before["version"] in rows, "New store missing decisions")
            actors = witness.sql('select "Reference" from "FoundationActorList"', primary).splitlines()
            check(all(r[k]["execution"] in actors for r in (before, after) for k in ("writeLine", "approval")),
                  "Workflow history missing")
            print(json.dumps(dict(image=initial["imageDigest"], before=before, after=after,
                                  primary=primary, databases=[current, proposed])), flush=True)
            continue
        else:
            raise ValueError("Unknown fixture step")
        print(step, flush=True)


if __name__ == "__main__":
    pilot.run(fixture, save=False)
