# Sharing a database in Packboat

## Saved version with a workspace server

On 22 December 2026, `npm --prefix src/Web run test:e2e -- Sqlite --saved-resource` passed against local Docker on product revision `e9b48f5`. The [test](../../../tests/saved-resource.mjs) reopens Harbor Notes v1 with an unassigned MongoDB requirement. Both the UI and API refuse review until the operator supplies the server. It verifies the [review](saved-resource-review.png), writes a unique note, signs in again and reads it before and after saving v2. The [redacted result](saved-resource.json) records the unchanged running version, image and container. The saved definition contains no server selection, generated account, physical database name or administrator password. The test removes its own application and server. This run covers Docker and the SQLite Packboat store.

## Allocation identity

The [allocation design](../../product/allocations.md) separates the database, its binding and the current scoped account. On product revision `90f79f08a899142bd5d63a2e9d1e22b4a00e373b`, the [signed-in test](../../../tests/workspace-resources.mjs) passed on local Docker with both [SQLite](allocations-sqlite.json) and [SQL Server](allocations-sqlserver.json) as the Packboat store. MongoDB held the application data in both runs. Run the test with `npm --prefix src/Web run test:e2e -- Sqlite --workspace-resources` or substitute `SqlServer`.

- Both applications asked for `notes` on one workspace server. Each wrote and read a different record with a separate scoped account. The server and volume matched, while the database names and allocation IDs differed.
- After writing real data, the test recreated the earlier journal shape for one disposable application and restarted the runner. Reading that receipt left its bytes, physical name, user, volume, container and record intact. Temporarily hiding the owning receipt and adding a duplicate owner each resulted in **Needs review**. Both cases blocked a change review and removal. Restoring the original ownership returned the application to **Ready**. No live workspace was upgraded.
- Changing to `archive` selected a different allocation. Returning to `notes` restored the original one. [Rotating credentials](allocation-rotation.png) kept the database, binding ID, image and records while replacing the scoped account. The other consumer retained its container and data.
- The test also rejected stale reviews, blocked removal of an in-use server, verified user revocation on removal and recovered from failed readiness and runner interruption. The SQLite saved-version and single-image-to-three-service composer checks passed again on this code.

## Give an application read-only access

Start with a workspace server and an application that already uses it. Save the reader as a version with a compatible logical database requirement. The pilot uses the current workspace's local environment on Docker.

1. As a workspace owner, open **Resources → Grant read-only access**. Select the writer's database, then the saved version, service and requirement that should read it. Check the image and database identifiers and choose **Confirm grant**. This creates a permission. The database user is created at deployment.
2. Open that saved version in **Applications**. Choose its server and select **Use existing allocation** for the approved service. The default still creates a private database. Review the version, read-only access and scoped account, then deploy.
3. Open **Resources** to see the writer, reader and independent databases. **Revoke access** shows which service will lose access. Confirming revocation blocks new use and removes the reader's database account. If the server is unavailable, restore it and retry revocation. A running reader can fail readiness. Revocation cannot retract data already read.

The [owner's decision](../../product/decisions/0011-allocation-grants.md) permits redeploying that exact version with a new account. A newer version requires a fresh grant. Removing an application drops its own user and retains the data. A grant can stay active with no running reader. Revoke it before removing the server.

The [signed-in test](../../../tests/database-grants.mjs) uses three separate saved applications with the same configurable sample image. This lets the test exercise the write path as the reader and observe MongoDB's own denial. The checks include owner and builder permissions, workspace boundaries, revocation after review, redeployment, removal in both orders, and retained data after the last unbind. Use `npm --prefix src/Web run test:e2e -- Sqlite --database-grants` or substitute `SqlServer`.

The [portal](../../../src/Portal/DatabaseGrantEndpoints.cs) resolves the saved recipient and checks authorization. The [runner](../../../src/Runner/DatabaseGrants.cs) serializes grant changes and deployment admission per workspace. The [MongoDB adapter](../../../src/Runner/ResourceProviders/MongoDatabase.cs) assigns one role on the selected database. This local pilot trusts the operator of the Docker engine. Separate named environments, shared configuration rollout and Kubernetes database bindings remain outside this check.

### Results on local Docker

On product revision `209be0d6e3d3de3114d8e660cf8a38a7e3affa64`, the signed-in journey passed on macOS arm64 with OrbStack running Linux arm64 containers. Both [SQLite](grants-sqlite.json) and [SQL Server](grants-sqlserver.json) stored Packboat's records. MongoDB stored the application data in both runs.

| Application | Database on the shared server | Observed behavior |
|---|---|---|
| Harbor Notes | Original, read and write | Wrote a note, served it to a new session and continued writing after Reporting was removed. |
| Reporting v1 | Original, independent read-only account | Read the note. MongoDB denied writes and access to Customer Portal's database with code 13. After revocation the running service became **Degraded** and a fresh login failed with code 18. |
| Customer Portal | Private, read and write | Kept its own record and running container. MongoDB denied access to the original database with code 13. |

The [owner's grant review](grant-review.png) opened from the keyboard. The [deployment review](reader-review.png) identified the selected database as read only. The [resource view](shared-readers.png) showed both the shared and private allocations. The [narrow review](reader-mobile.png) and [narrow resource view](shared-readers-mobile.png) fit a 390-pixel viewport without horizontal scrolling.

Packboat refused a stale deployment after revocation. A fresh grant allowed repeated deployments of Reporting v1, each with a new account. Reporting v2 required its own grant even with the same image. Both removal orders preserved access for the remaining application. An unused grant still blocked server removal after a runner restart. After the final unbind and revocation, the original database held both records and the server had zero scoped users.

The .NET and web builds, OCI and resource contract checks, and SQLite saved-version regression passed. The .NET build reported ASPIRE010 for the disabled Aspire CLI bundle. These checks exercised successful online revocation. They did not interrupt a revocation while MongoDB was unavailable.

On the same product revision, `tests/local-kubernetes.sh Sqlite` passed the [stateless regression](grants-kubernetes-regression.json) on a disposable kind v1.33.4 cluster. The same saved version and digest ran on Docker and Kubernetes. The checks covered a private peer read, a scoped secret, stale destination and replay rejection, partial failure cleanup, restart and removal with Docker still serving requests. The harness removed its cluster, network and operator configuration. Kubernetes database grants were outside this run.

## Independent databases

Two independently deployed applications can share the cost and maintenance of one database server while keeping separate databases and accounts. A server outage affects both applications. Use a dedicated resource when independent availability or capacity matters.

![Two applications using separate databases on one workspace resource](resources.png)

## Try it locally

1. Open **Environments → Databases → Create database server**. Enter a new network name such as `team-data`, set a unique administrator password and keep it for the retained volume. Review the image and storage, then deploy. Wait for **Running**.
2. Open **Applications → New application**. In the local pilot select **Local development registry**, enter `harbor-notes:bindings` and choose **Inspect**. Give the service a unique name such as `notes-a`. Select **Local HTTP**, port `8080` and readiness path `/notes`. That path reads the database.
3. Choose **Add resource**, select `team-data`, enter `notes` for the database name and keep the `MONGO_` prefix. Choose **Connect resource → Deploy… → Review deployment → Deploy application**. For a dedicated server, select the new provider option instead.
4. Repeat with `notes-b` and the same database server. Open both apps and write different notes. **Databases** lists both connections. Expand each database label for its full identifier. Use the application links to inspect each consumer.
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
dotnet test --project tests/Packboat.Tests --no-build
npm --prefix src/Web run test:e2e -- Sqlite --workspace-resources
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
```

The workspace resource suite, application composer regression, OCI checks and Docker Hub suite passed. The first Docker Hub run timed out looking for the registry link during a web rebuild. The complete rerun with a stable web build passed, including authenticated retained storage. The existing pilot's standalone services were still running after the preview restarted.

Local build diagnostics still include NU1903 for Microsoft.Bcl.Cryptography 10.0.2 and ASPIRE010 for the disabled Aspire CLI bundle. This pilot does not change those dependencies, hosted deployments or release gates.
