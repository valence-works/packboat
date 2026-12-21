# Sharing a database in Packboat

## Saved version with a workspace server

On 22 December 2026, `npm --prefix src/Web run test:e2e -- Sqlite --saved-resource` passed against local Docker on product revision `e9b48f5`. The [test](../../../tests/saved-resource.mjs) reopens Harbor Notes v1 with an unassigned MongoDB requirement. Both the UI and API refuse review until the operator supplies the server. It verifies the [review](saved-resource-review.png), writes a unique note, signs in again and reads it before and after saving v2. The [redacted result](saved-resource.json) records the unchanged running version, image and container. The saved definition contains no server selection, generated account, physical database name or administrator password. The test removes its own application and server. This run covers Docker and the SQLite Packboat store.

## Allocation identity

The [allocation design](../../product/allocations.md) separates the database, its binding and the current scoped account. On product revision `90f79f08a899142bd5d63a2e9d1e22b4a00e373b`, the [signed-in test](../../../tests/workspace-resources.mjs) passed on local Docker with both [SQLite](allocations-sqlite.json) and [SQL Server](allocations-sqlserver.json) as the Packboat store. MongoDB held the application data in both runs. Run the test with `npm --prefix src/Web run test:e2e -- Sqlite --workspace-resources` or substitute `SqlServer`.

- Both applications asked for `notes` on one workspace server. Each wrote and read a different record with a separate scoped account. The server and volume matched, while the database names and allocation IDs differed.
- After writing real data, the test recreated the earlier journal shape for one disposable application and restarted the runner. Reading that receipt left its bytes, physical name, user, volume, container and record intact. Temporarily hiding the owning receipt and adding a duplicate owner each resulted in **Needs review**. Both cases blocked a change review and removal. Restoring the original ownership returned the application to **Ready**. No live workspace was upgraded.
- Changing to `archive` selected a different allocation. Returning to `notes` restored the original one. [Rotating credentials](allocation-rotation.png) kept the database, binding ID, image and records while replacing the scoped account. The other consumer retained its container and data.
- The test also rejected stale reviews, blocked removal of an in-use server, verified user revocation on removal and recovered from failed readiness and runner interruption. The SQLite saved-version and single-image-to-three-service composer checks passed again on this code.

These checks cover private allocations on a shared server. A second application reading the first application's records requires a separate grant. That part of the pilot is pending.

## Independent databases

Two independently deployed applications can share the cost and maintenance of one database server while keeping separate databases and accounts. A server outage affects both applications. Use a dedicated resource when independent availability or capacity matters.

![Two applications using separate databases on one workspace resource](resources.png)

## Try it locally

1. Open **Workbench → Resources → Create resource**. Enter a new network name such as `team-data`, set a unique administrator password and keep it for the retained volume. Review the image and storage, then deploy. Wait for **Running**.
2. Open **Applications → Compose application**. In the local pilot select **Local development registry**, enter `harbor-notes:bindings` and choose **Inspect**. Give the service a unique name such as `notes-a`. Select **Local HTTP**, port `8080` and readiness path `/notes`. That path reads the database.
3. Choose **Add resource**, select `team-data`, enter `notes` for the database name and keep the `MONGO_` prefix. Choose **Connect resource → Review deployment → Deploy application**. For a dedicated server, select the new provider option instead.
4. Repeat with `notes-b` and the same workspace resource. Open both apps and write different notes. **Resources** lists both connections. Expand each database label for its full identifier. Use the application links to inspect each consumer.
5. On the first application's connection choose **Change binding** and enter `archive`. Check the impact, apply and reopen the app at its current address. **Restore previous database** reconnects the original data after review. Keeping the same name rotates credentials. No data is copied.

[Composer](binding-draft.png) · [Change review](binding-review.png) · [Mobile resources](resources-mobile.png)

The signed-in pilot has a separate local `bindings` tag for the [configurable sample](../../../samples/harbor-notes/server.mjs). On another checkout, build that sample once in the workspace's local development registry using the [test setup](../../../tests/workspace-resources.mjs). Earlier images can continue using their original fixed database. Existing standalone services stay in Deployments and are never adopted as managed resources automatically.

## Ownership and recovery

- A workspace resource has an independent launch and volume. A dedicated resource belongs to the application. The runner checks the exact launch identity, rejects ungrouping that would orphan a binding, and blocks removal of a referenced resource. Removing an application revokes its scoped user. Named volumes and previous databases are retained.
- The [provider declaration](../../../src/Persistence/ResourceProviders/DatabaseResources.cs) pins the MongoDB image index, private port, storage, user and bootstrap keys. The [runner adapter](../../../src/Runner/ResourceProviders/MongoDatabase.cs) provisions one read/write role on the generated database. Applications receive the configured prefix plus `HOST`, `DATABASE`, `USER` and `PASSWORD`. The user authenticates against `admin`. The server receives the administrator password. Reviews expire after 15 minutes. Receipts omit secret values and logs are hidden for containers with secrets. Local Docker operators can inspect the environment. The workspace network provides connectivity, so the data isolation boundary is database authorization.
- [Change reviews](../../../src/Portal/LocalDockerTarget.Bindings.cs) pin the application revision, resource launch and consumer set. [The runner](../../../src/Runner/ResourceBindings.cs) rechecks those identities, creates a fresh account and uses the existing local image digest. It replaces only the selected container. Expect a short interruption and possibly a different loopback port. A failed HTTP readiness check restores the old container. **Recover binding** completes cleanup after an interrupted operation using the last committed revision. Check the resource and Docker first.
- This local pilot supports one managed database binding per consumer. Automatic reconfiguration requires an owned, unshared HTTP consumer with a readiness path, no named volume and no dependents. It changes the logical database or credentials on the same server. Selecting another server, migrating data and provisioning cloud resources are separate operations.

## Local evidence · 21 December 2026

The [signed-in test](../../../tests/workspace-resources.mjs) used SQLite, Chromium and Docker on Linux arm64. Both applications ran Harbor Notes digest `sha256:64a2be3a99ae3e830b41d0f3f04656f9f257f16372f82776db9b9323ca9e468c` against one MongoDB platform digest `sha256:6661e5c4a860b1a0dbb9101f7b84a382b0d3d5698e04d74c478890050f53ea7d`.

- Both applications requested `notes`. Each read back only its own records. Each authenticated account had exactly one `readWrite` role on its own database. The test checked the public review and application receipts for exposure of the administrator password.
- A stop degraded both applications. Restart restored their reads. A database switch and restore preserved the other consumer's container ID and records. An outdated revision, a changed consumer set and an unavailable resource each blocked application of a previous review.
- Removing one application revoked only its user. The server remained available to the other. Last-consumer removal left zero scoped users. A dedicated server was removed with its application.
- A separate fixture returned HTTP 503 for a replacement database. Rollback preserved the original container and records. A second attempt interrupted by stopping the isolated test runner recovered from the saved intent.
- The test also exercises a keyboard action, the narrow layout, invalid provider and ownership requests, organization access and server-side removal guards.

Run the suite from the repository root with the local development prerequisites. If Docker has exhausted its default network pool, set `PACKBOAT_PILOT_SUBNET_SERVICES` to an unused local subnet for the browser checks.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run build
dotnet run --project tests/OciRegistryChecks --no-build
npm --prefix src/Web run test:e2e -- Sqlite --workspace-resources
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
```

The workspace resource suite, application composer regression, OCI checks and Docker Hub suite passed. The first Docker Hub run timed out looking for the registry link during a web rebuild. The complete rerun with a stable web build passed, including authenticated retained storage. The existing pilot's standalone services were still running after the preview restarted.

Local build diagnostics still include NU1903 for Microsoft.Bcl.Cryptography 10.0.2 and ASPIRE010 for the disabled Aspire CLI bundle. This pilot does not change those dependencies, hosted deployments or release gates.
