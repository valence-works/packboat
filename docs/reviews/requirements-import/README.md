# Phase 5.8 · Rivetline to Packboat

A signed-in owner opens **Deployments**, chooses the connections for an operator-prepared placement and selects the [original application-requirements.json](application-requirements.json) downloaded from Rivetline. **Review deployment** resolves the logical names against that environment. **Deploy application** confirms the reviewed inputs, initializes empty stores and starts the pinned local image. The receipt records the readiness check at launch. Reloading it does not perform a new health check.

[File selection](import-file.png) · [Development review](import-Development.png) · [Narrow review](import-mobile.png) · [Staging receipt](receipt-Staging.png) · [Browser run](import.json)

## Observed results

Both placements imported the same file with SHA-256 `5a0fcf1ce4e8086f608672c3cdae4aa95c67ddc79e22624a2d50fdca6f15abd9`. Both ran the Linux ARM64 image with manifest digest `sha256:6585dd2bbe5f64e0e6b3b60d08d4f266e3bad40988318fc0db4b1e8f4a80011c`.

| Placement | PostgreSQL binding for both consumers | Write Line | Purchase Approval for 500 | Incidents | Readback after restart |
| --- | --- | --- | --- | --- | --- |
| Development | `primary` → `development_approval` | Completed | Automatic | 0 | Passed |
| Staging | `primary` → `staging_approval` | Completed | Automatic | 0 | Passed |

## Scope and trust

The local operator loads the verified ARM64 OCI archive into Docker. The [Rivetline build receipt](build-receipt.json) identifies the platform manifest. Both Studio builds produced the same platform manifest digest even though the archive checksums differ. The pilot checks the platform manifest digest on the created container. The [separate operator approval](../../../tools/RequirementsPilot/approved-rivetline.json) pins the two reviewed plans, mapping, consumers and image. A requirements upload cannot authorize an arbitrary image, command, secret, connection string or registry pull.

Use the [local pilot settings](../connection-change/README.md#operating-boundary). For a new unlinked placement the operator prepares private `placement.json`, `authority.json`, `access/` and an `import-image` text file containing the approved image digest under the organization and placement directory. The [fixture](../../../tools/RequirementsPilot/import_fixture.py) shows this setup for disposable databases. The local runner retains the exact accepted bytes as `application-requirements.json` and the launch receipt as `current.json`. Failed or cancelled reviews do not install a manifest. If startup or receipt recording is uncertain, an `applying` marker blocks retries until the operator reconciles the placement and stores.

Review tickets expire after 15 minutes. A different owner, organization, placement, manifest or grant requires a new review. A shared deployment stays on its recorded binding. For a split deployment the operator can stage a replacement grant under the existing connection change rules and remove `import-image` to enable that flow. No general migration, credential rotation or hosted deployment is implied.

## Reproduce

Use the [Packboat test prerequisites](../../../README.md#exercise-the-first-slice), an ARM64 Docker engine with the approved Rivetline image and the PostgreSQL image from the [headless run](journey.json) loaded, and the ACS checkout at `50a83ea` for its independent runtime witness. The runner consumes the file directly without running Keelchart. On a Docker engine with exhausted address pools, set `PACKBOAT_PILOT_SUBNET_DEVELOPMENT` and `PACKBOAT_PILOT_SUBNET_STAGING` to different available private subnets.

```sh
export ACS=/absolute/path/to/application-capability-spec
pilot=tools/RequirementsPilot
exports="$PWD/docs/reviews/requirements-import"
export RIVETLINE_REQUIREMENTS="$exports/application-requirements.json"
out=$(mktemp -d)
dotnet build Nuplane.Portal.slnx
dotnet build "$pilot" -c Release
npm --prefix src/Web ci
npm --prefix src/Web run build
(cd src/Web && npx playwright install chromium)
npm --prefix src/Web run test:e2e -- Sqlite --requirements-import
python3 -B "$pilot/prove.py" "$ACS" "$out/journey.json" "$RIVETLINE_REQUIREMENTS"
python3 -B "$pilot/reconfigure.py" "$ACS" "$out/reconfigured.json" "$exports/split-requirements.json"
```

The [signed-in test](../../../tests/requirements-import.mjs) uses SQLite for portal metadata. The deployed applications use separate private PostgreSQL servers. The test verifies permissions, cancellation, invalid files, modified bytes, assignment drift, duplicate apply, receipt reload and the original file hashes. Each placement executes Write Line and Purchase Approval, checks persisted rows and absence of the other placement's records, restarts and reads back both executions and the decision.

The [headless test](journey.json) adds refusal cases for missing or foreign assignments, image and mapping changes, unsupported roles and physical values. The [split export](split-requirements.json) comes from a [second verified Studio build](split-build-receipt.json) with the same platform image. Its [separate headless test](reconfigured.json) exercises failed startup, automatic recovery and a reviewed switch to a separately prepared Decisions database. The test operator copies data with writers idle. The original Workflows database retains all four executions.

Both placements run in development mode with temporary credentials. The pilot is isolated from hosted environments and Elsa 4 GA. The existing build reports NU1903 for Microsoft.Bcl.Cryptography 10.0.2. Keep the fixture local.
