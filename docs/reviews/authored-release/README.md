# From a Packboat preset build to two environments

Open **Workbench → hello-host → Build plan** as a Contoso builder. Choose **Elsa Essentials** under **Application preset**. The build with **Route purchase approvals** has one published application release. Expand **Composition and build evidence** for its plan, distribution lock, receipt and requirements. Development and Staging each show the database bound to `primary`, both consumers, and the server's readiness. The earlier imported build has its own controls below this panel.

[Desktop](ready.png) · [Narrow layout](ready-mobile.png) · [Runtime evidence](observation.json)

## Local proof

Packboat published build `bcdd69d5` to the local registry as release `sha256:4273b2a749e8…`. The registry configuration and all four evidence layers matched the reviewed build. Both placements used the same server image `sha256:6585dd2bbe5f…`. The build inputs, archive, receipt, manifest and release record stayed byte-identical across deployments. The previous deployments retained their container IDs and start times.

| Environment | Database | Workflows and Decisions | Approval for 500 |
| --- | --- | --- | --- |
| Development | `development_bcdd69d5` | Shared `primary` | Automatic |
| Staging | `staging_bcdd69d5` | Shared `primary` | Automatic |

Each placement has its own PostgreSQL container, internal network and credentials. Both ran Write Line and Purchase Approval with zero incidents. Each database contained its own executions, output and decision version. Neither contained the corresponding records from the other environment. API and SQL readback passed after each application server restarted independently. These local databases use disposable storage. Stopping a database container loses its contents.

## Reproduce with a fresh build

Use the [installed authoring pilot](../unified-presets/README.md), a running local registry and the ACS checkout in `ACS`. Set `PACKBOAT_PRESET_BUILD` to the full ID of the latest verified Essentials + Decisions build. The browser test checks this selection before publishing. The operator tool validates the approved image and application requirements, then associates the deployment profile with the release's preset and revision. It never imports a second build or copies grants from another release.

```sh
org=22222222-2222-4222-8222-222222222221
project=22222222-2222-4222-8222-222222222222
export PACKBOAT_PRESET_BUILD="${PACKBOAT_PRESET_BUILD:?Set the verified build ID}"
dotnet build tools/RequirementsPilot -c Release
node tests/application-release.mjs --publish
python3 -B tools/RequirementsPilot/release.py "$ACS" "$PWD/.artifacts/dev" "$org" "$project" "$PACKBOAT_PRESET_BUILD" --from-release
python3 -B tools/RequirementsPilot/release.py "$ACS" "$PWD/.artifacts/dev" "$org" "$project" "$PACKBOAT_PRESET_BUILD" --add-environment Staging
node tests/release-bindings.mjs --deploy
node tests/release-bindings.mjs --staging --deploy
python3 -B tools/RequirementsPilot/verify-environments.py "$ACS" "$PWD/.artifacts/dev" "$org" "$project" "$PACKBOAT_PRESET_BUILD"
```

The two setup commands provision disposable stores once. If Docker needs explicit free internal subnets, set `PACKBOAT_PILOT_SUBNET_DEVELOPMENT` and `PACKBOAT_PILOT_SUBNET_STAGING` before provisioning. The final command writes sample records and restarts only the two selected application servers. To check existing deployments without changing them, run the browser checks without `--publish` and `--deploy`.
