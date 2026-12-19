# Phase 5.4 · One application, two PostgreSQL bindings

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

The seven refusal cases cover missing defaults, a foreign explicit assignment over a valid default, assignment revision drift, review replay across placements, image substitution, an unsupported read-only role and a missing consumer. The pilot has no portal route or general-purpose launch API. It does not qualify hosted deployment, production migration policy or credential rotation.
