# Phase 5.9 · Build in Rivetline and deploy in Packboat

1. Open the **Purchase approvals** recipe in local Rivetline Studio. Choose **Review build** and **Approve and build**. Wait for **Verified** and note the build ID in the address bar. [Review](studio-review.png) · [Verified build](studio-result.png)
2. Sign in to the local Packboat preview as `pilot-owner` with the development fixture password `nuplane-local-only`. Open **Deployments → Purchase approvals · Development connections**. The organization-wide registry deployment has its own status. Use the environment connection links to see these deployments. Choose **Refresh builds** if Studio has just finished a build.
3. Choose that build and a PostgreSQL database. **Review deployment** shows the resolved database for both consumers. Expand **Deployment details** for the build ID and image digest. Cancel to leave the databases untouched. [Choose a build](select.png) · [Mobile picker](select-mobile.png) · [Review](review-Development.png) · [Mobile review](review-mobile.png)
4. Choose **Deploy application**. Packboat verifies and loads the archive, checks the empty store again, launches the application and waits for readiness. **Check readiness** probes the deployed application again. [Development receipt](receipt-Development.png)
5. Return to **Deployments** and open **Purchase approvals · Staging connections**. Choose the same build and review the different database before deploying. [Staging receipt](receipt-Staging.png)

## What ran

The [Studio build receipt](build-receipt.json) and [Packboat run](interactive.json) identify the same Linux ARM64 image. Both environments used build `beae5ee8-48f2-44c5-85ad-bf04663a0415` and the [unchanged shared requirements](../requirements-import/application-requirements.json).

| Placement | PostgreSQL database | Write Line | Purchase Approval for 500 | Incidents | Restart readback |
| --- | --- | --- | --- | --- | --- |
| Development | `development_approval_alternate` | Completed | Automatic | 0 | Passed |
| Staging | `staging_approval` | Completed | Automatic | 0 | Passed |

The [signed-in test](../../../tests/interactive-import.mjs) checked keyboard cancellation, narrow layout, changed build and database selections, foreign database rejection, duplicate confirmation, receipt reload and readiness. The [driver](../../../tools/RequirementsPilot/preview.py) compared both download checksums with the recorded launch, checked the saved manifest, executed both workflows, verified the PostgreSQL rows and isolation, then restarted the applications and read the results back. The deployed applications use separate PostgreSQL servers. The local portal uses SQLite for its own metadata.

## Run locally

Use a trusted Linux ARM64 Docker engine with the pinned PostgreSQL image from the [Phase 5.8 run](../requirements-import/journey.json), `quay.io/keycloak/keycloak:26.5.6` and `registry:2` already loaded. Use .NET 10, Python 3, OpenSSL, Node 22 and the ACS checkout at `50a83ea` for the local provisioning and workflow checks. Connect to a local Studio worker with the approved Essentials + Decisions shared plan. Set the recipe GUID from its address bar. The runner connects to an operator-configured loopback HTTP origin only.

```sh
export ACS=/absolute/path/to/application-capability-spec
export RIVETLINE_ORIGIN=http://127.0.0.1:15872
export RIVETLINE_RECIPE=b31a2567-0f88-41d2-a85e-633b72688bd5
dotnet build Nuplane.Portal.slnx
dotnet build tools/RequirementsPilot -c Release
npm --prefix src/Web ci
npm --prefix src/Web run build
(cd src/Web && npx playwright install chromium)
python3 -B tools/RequirementsPilot/preview.py "$ACS"
```

Open the URL printed after setup. The default portal and runner ports are 15891 and 15892. Set `PACKBOAT_PREVIEW_PORT` to change the first port. If Docker has exhausted its default pools, set `PACKBOAT_PILOT_SUBNET_DEVELOPMENT` and `PACKBOAT_PILOT_SUBNET_STAGING` to separate unused subnets. To run the automated proof, supply a second argument with an empty output directory. That mode shuts down after verification.

The preview creates an isolated development tenant and two disposable databases per placement. Each placement accepts one initial deployment. Stop the foreground preview with Ctrl+C to remove its temporary containers, volumes, networks and files. Restart for fresh placements. The verified image remains in Docker. Never use these accounts or databases for real data.

## Boundaries

The operator selects one trusted local Studio recipe, an [approved image and plan](../../../tools/RequirementsPilot/approved-rivetline.json) and placement-specific grants. Only owners can review and deploy. Packboat lists up to 20 recent eligible builds and binds the 15-minute approval to the owner, placement, Studio selection, archive hash and reviewed inputs. At apply it retrieves the requirements again and checks the archive checksum and OCI index before loading it. The launcher checks the created container’s manifest digest. Credentials stay with the runner. An uncertain launch requires operator reconciliation.

The integration uses Studio’s build listing and download API. Studio remains responsible for creating images. Packboat’s [future build provider](../../product/decisions/0008-image-build-providers.md), arbitrary registry imports, hosted rollout, general-purpose PostgreSQL provisioning and data migration are outside this pilot. The [standalone file workflow](../requirements-import/README.md) remains available on placements without a Studio source. The existing NU1903 warning for Microsoft.Bcl.Cryptography 10.0.2 remains. This development pilot is independent of Elsa 4 GA.
