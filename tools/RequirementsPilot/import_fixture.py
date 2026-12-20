"""Prepare grants, then independently witness the two browser-created deployments."""
import hashlib
import json
import os
from pathlib import Path
import sys
import prove as pilot
from prove import HERE, check, data, docker, invoke, write


def fixture():
    root, pilot.org, manifest, *ids = sys.argv[2:]
    pilot.token = os.environ["PACKBOAT_PILOT_TOKEN"]
    pin = json.loads((HERE / "approved-rivetline.json").read_bytes())
    original = Path(manifest).read_bytes()
    folders = []
    for name in ("Development", "Staging"):
        placement, environment = ids[:2]
        ids = ids[2:]
        folder = Path(root) / pilot.org.replace("-", "") / placement.replace("-", "")
        folder.mkdir(mode=0o700, parents=True)
        folders.append(folder)
        pilot.work = folder
        data.update(targets=[], stores=[], assignments=[])
        pilot.provision(name, invoke("engine"), (placement, environment))
        pilot.environments[-1]["placement"].rename(folder / "placement.json")
        write(folder / "authority.json", data)
        (folder / "import-image").write_text(pin["imageDigest"])
    print("ready", flush=True)
    for line in sys.stdin:
        step = line.strip()
        if step == "drift":
            file = folders[0] / "authority.json"
            grant = json.loads(file.read_bytes())
            grant["assignments"][0]["revision"] += 1
            write(file, grant)
            check(not docker("container", "inspect", "-f", "{{.Id}}", pilot.environments[0]["host"], required=False),
                  "Unexpected launch during review")
            print(step, flush=True)
        elif step == "verify":
            for env, folder in zip(pilot.environments, folders):
                check((folder / "application-requirements.json").read_bytes() == original, "Export changed")
                check(not list(folder.glob("*.upload")) and not list(folder.glob("*.review")), "Review residue")
                receipt = (folder / "current.json").read_text()
                launch = env["launch"] = json.loads(receipt)
                grant = json.loads((folder / "authority.json").read_bytes())
                check(launch["manifestSha256"] == "sha256:" + hashlib.sha256(original).hexdigest() and
                      launch["imageDigest"] == pin["imageDigest"] and launch["planDigest"] == pin["planDigest"] and
                      launch["connectionId"] == grant["assignments"][0]["connectionId"], "Receipt mismatch")
                for file in (folder / "access").glob("*/*.json"):
                    for key, value in json.loads(file.read_bytes()).items():
                        if key != "username":
                            check(value not in receipt, "Credential found in receipt")
            pilot.verify_deployments()
            print(json.dumps(dict(isolatedStores=True, restartReadback=True, deployments=[
                dict(**env["launch"], runtime=env["result"]) for env in pilot.environments])), flush=True)
        else:
            raise ValueError("Unexpected step")


if __name__ == "__main__":
    pilot.run(fixture, save=False)
