# Packboat application requirements pilot

## Phase 5.9 · Interactive deployment

[Run the local preview](../../docs/reviews/interactive-import/README.md) or [review the interaction design](interactive.md). Choose a verified Studio build and an approved PostgreSQL database for each environment. Packboat imports the original requirements and OCI archive and checks readiness.

## Phase 5.8 · Import from Rivetline

[Review the import flow](import.md) or [reproduce the signed-in journey and headless checks](../../docs/reviews/requirements-import/README.md). The optional third argument to `prove.py` or `reconfigure.py` is the exported requirements file. Omitting it retains the earlier fixtures.

## Phase 5.6 · Signed-in review

[Review the user journey](ui.md) or [run the signed-in connection change test](../../docs/reviews/connection-change/README.md). This opt-in local UI uses the Phase 5.5 change and recovery path.

## Phase 5.4 · One application, two PostgreSQL bindings

This headless Packboat pilot consumes Keelchart's [application requirements](application-requirements.json). Development and Staging each resolve the logical connection `primary` through their own Packboat environment default. The operator [approval](approved-image.json) pins the plan, mapping, consumer set, platform manifest and locally loaded OCI index from the Phase 5.3 native receipt. The [run receipt](receipt.json) shows the same image and manifest digests alongside different placement, resource and connection identities.

The [adapter](Program.cs) accepts the shared relational read/write profile for this application. It reviews the complete manifest and placement, then uses Packboat's [PostgreSQL authority](../../src/Runner/WorkbenchProjectionAuthority.cs) to check scope, assignment precedence, access revisions, engine, bridge membership and empty stores. It checks the review again before creation and rechecks the grant before startup. [LocalBerths](../../src/Runner/LocalBerths.cs) passes private settings to Docker through a temporary access-restricted file. The adapter verifies the created container's platform digest before starting it.

Each placement has its own internal bridge and disposable PostgreSQL server. The application uses one native default resource in both environments. Only the runner supplies the physical connection string. The application runs in Development mode on both local placements, with temporary identity and auxiliary SQLite stores. Staging is a placement name here. No cloud environment, registry or running portal is involved.

## Reproduce

Use .NET 10, Python 3, OpenSSL, local Linux ARM64 Docker, and the application-capability-spec checkout at `50a83ea`. Set `ACS` to that checkout's absolute path. The exact Phase 5.3 native image and its PostgreSQL image must already be loaded. This experiment runs the retained image without publishing or rebuilding it. Keep it isolated because the historical host restore reported NU1903 for Microsoft.Bcl.Cryptography 10.0.2.

From the Packboat repository root, regenerate and compare the manifest, then exercise the runner.

```sh
pilot=tools/RequirementsPilot
out=$(mktemp -d)
dotnet build "$ACS/Keelchart.slnx" -c Release
python3 -B "$pilot/export_manifest.py" "$ACS" "$out/application-requirements.json"
cmp "$out/application-requirements.json" "$pilot/application-requirements.json"
dotnet build "$pilot" -c Release
python3 -B "$pilot/prove.py" "$ACS" "$out/receipt.json"
```

[Export](export_manifest.py) reuses the ACS image probe and Keelchart CLI. The Packboat adapter reads standalone JSON and has no Keelchart dependency. The [test driver](prove.py) provisions temporary grants and servers, invokes Packboat review and apply, then uses the Phase 5.3 workflow and SQL checks. Write Line and Purchase Approval must finish without incidents. The driver checks that the other placement's executions and decision asset are absent, restarts each application and reads back both executions and the approval. It checks the reviews and receipt for credential values and removes temporary containers, volumes, networks and files.

The original seven refusal cases covered missing defaults, a foreign explicit assignment over a valid default, assignment revision drift, review replay across placements, image substitution, an unsupported read-only role and a missing consumer. The driver now also checks for changed plan and mapping metadata and rejects physical connection strings. The Phase 5.4 adapter runs without the portal. It does not qualify hosted deployment, production migration policy or credential rotation.

## Phase 5.5 · Change only the Decisions binding

The same ARM64 image also supports Keelchart's approved [explicit override plan](split-requirements.json). This run starts with Workflows on the environment default and Decisions on a separate database. Only the physical assignment for the second connection changes. Both deployments use the same split manifest. Moving from a shared to a split application plan is outside this test.

Use the prerequisites above. Run the proofs sequentially if Docker has limited address space.

```sh
python3 -B "$pilot/export_manifest.py" "$ACS" "$out/split.json" --split
cmp "$out/split.json" "$pilot/split-requirements.json"
python3 -B "$pilot/reconfigure.py" "$ACS" "$out/reconfiguration-receipt.json"
```

[The driver](reconfigure.py) exercises the headless adapter and records a [receipt](reconfiguration-receipt.json).

1. Bootstrap the two empty stores on a private disposable PostgreSQL server. Run Write Line and Purchase Approval and check their persisted records.
2. Review a new Decisions binding against the active container, launch, start time, data volume and previous connection. A keyed fingerprint on the launch pins the primary assignment, physical store, host access, placement, network and application intent. The runner resolves grants again before creating and starting a replacement. Assignment and access revision drift invalidate approval. A changed primary or absent override blocks review. The original process must keep its start time through all four refusals.
3. Exercise a genuine failure with a missing destination database. [The replacement](ActiveDeployment.cs) reuses the auxiliary volume, stops the old writer and starts the candidate under the EF Validate policy. Application readiness decides success. On failure Packboat removes the candidate, restarts the previous container with its original settings and checks readiness. The driver requires PostgreSQL evidence of the failed connection, authenticated readback, SQL checks and rejection of the old review after restart.
4. With test clients idle, the fixture prepares the destination separately using a PostgreSQL dump and restore. Review again and switch. Check both old and new results, all four executions on the original primary, and the new decision exclusively on the new database. Reject replay of the superseded review, restart and read both results again.

This is a single-operator, stop/start experiment with a brief interruption. It covers recoverable startup failure while the runner is alive. It assumes a prepared destination and a trusted local Docker engine. It does not automate data migration, reverse database writes, provide crash recovery or guarantee availability during replacement. Phase 5.5 left the portal and hosted deployment paths unchanged. It has no Elsa 4 GA dependency.
