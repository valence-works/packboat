# Review a Workbench deployment with PostgreSQL

An organization owner starts from a saved application placement on a controlled local Docker target. Use **Review Workbench PostgreSQL** to open the existing placement review. Select shared primary or paired diagnostics, then review the pinned artifact, environment, target and named storage assignments. Each displayed reference carries the assignment, connection, resource and access revisions used for confirmation. The operator can return to the placement or edit the layout before confirming. The receipt carries the approved configuration through the launch record.

The runner owner prepares the target and approved connections ahead of time. A missing, conflicting or unavailable assignment leaves review open with an explanation and no launch. A stale assignment after review requires a fresh review. Read-only members can inspect the template and its supported layouts. Confirmation and background runner checks follow the existing placement authorization and target rules. An owner reopens the launch receipt to verify the exact artifact and HTTP readiness.

The scoped acceptance is to obtain a signed-in review of the exact ARM64 Workbench image, confirm a valid named primary assignment and a valid explicit paired exception, reject missing, conflicting and stale input, then correlate a real workflow execution and scoped EF tooling to the approved PostgreSQL target.

## Pinned inputs

The two embedded shell overlays are the exact nonsecret files from #79's native qualification. Their digests are part of the template contract. The approved Workbench source and producer are pinned in that template. [Architecture gate](https://github.com/valence-works/packboat/issues/79) · [Implementation #78](https://github.com/valence-works/packboat/issues/78)

## Controlled runner configuration

Set `Runner:WorkbenchPostgres:AuthorityFile` on the local runner to the absolute path of a version 1 JSON authority file. The runner owner prepares it for one organization, environment and placement on the enrolled Docker engine. `targets` identifies that scope, placement, engine, target revision, named Docker bridge ID, and the protected Workbench host-settings reference. `stores` identifies the same scope, connection and resource revisions, protected access reference, database name, port, and PostgreSQL container ID and name on that bridge. `assignments` designates one environment default for `primary-persistence` or an explicit placement assignment. `diagnostics-persistence` requires an explicit placement assignment. The paired layout requires two distinct database names on the same approved PostgreSQL server. The review uses the existing placement, target, artifact and launch identities. The assigned PostgreSQL server must be the bridge’s sole active member at review, launch and same-container restart. Shared bridge deployments require separate endpoint qualification.

The authority files belong to the runner owner. The adjacent `access` directory uses the hyphenless reference UUID and SHA-256 of the opaque revision as the file path, `access/<id>/<revision-sha256>.json`. Keep files private to the runner account. A PostgreSQL access file contains `username` and `password`. A Workbench host-settings file contains the four pinned runtime recovery, hierarchy and identity values. The authority provides separate hashes for those immutable files. The runner verifies them before creating the container. Store values travel only in a private per-attempt Docker env file. The approved receipts contain reference IDs, revisions and a keyed authority fingerprint. Superseding a store or an access revision requires a fresh review.

### Provisioning and canonical identity

The runner authority file is a provisioning adapter for the pinned, controlled Docker target. It receives a scoped snapshot of assignment, connection, resource and access-reference identities from the runner operator. Packboat's deployment review and launch receipt use those IDs and revisions. Before generalizing this path, reconcile provisioned IDs and revisions with Packboat's canonical connected resource and connection records. The same canonical identity must survive assignment and credential changes. Conflicting, inaccessible, deleted and revoked canonical records must prevent admission and preserve recorded history. [Projection gate](https://github.com/valence-works/packboat/issues/79) · [Connection and resource lifecycle](https://github.com/valence-works/packboat/issues/78)

### Disposable bootstrap

The chosen placement is Development. The pinned Workbench process uses its native Production profile. The normal migration policy is `Validate`. The separate runner grant may request `bootstrapEmptyStores` for disposable qualification. The reviewed bridge and its only attached PostgreSQL server must both carry the placement-specific `io.packboat.workbench-qualification=<organization UUID>/<placement UUID>` label. The PostgreSQL server has no published host ports and belongs to that one bridge.

Before review and again before container creation and start, the runner opens a read-only PostgreSQL session over the exact server container's local socket. Each selected database must have the empty schema and no user relations, routines, types, extensions or large objects. An unavailable observation, populated database or mismatched fixture scope refuses bootstrap. Every bootstrap container requires a fresh deployment review before it can be replaced. The runner refuses to restart it. A later approval uses `Validate` and requires the native auxiliary stores to be prepared. The confirmation shows the runner-approved migration policy and any preparation revision. The stopped bootstrap receipt directs an operator to remove the container and review a new deployment.

Run the bounded signed-in browser proof on a native ARM64 Docker engine with the pinned Elsa CLI payload from the #79 qualification. Load `postgres:17.12` into the local Docker engine first. The fixture uses the local image under `--pull never`.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web ci
npm --prefix src/Web run build
docker pull postgres:17.12
PACKBOAT_WORKBENCH_EF_TOOL=/path/to/elsa-cli-4.0.0-preview.907 \
  node tests/slice.mjs Sqlite --workbench-postgresql
```

## Signed-in implementation evidence

On the independently accepted original head `2bd423a`, the 5 December 2026 run used the pinned Workbench ARM64 platform manifest `sha256:cf4a72a016fb7c86ee9040e4121c2b44d26aca7166af35d2abfc87241a6f586e`. The placement review froze the same OCI identity for shared primary and paired diagnostics. Confirmation used the keyboard. The reviewed shell overlay hash matched the mounted file, and Docker reported a read-only mount. Both launches returned application HTTP readiness. Replacement reused the same Packboat volume identity, and the final launch linked to Development placement `f9089154-e857-433f-9943-7c174e3c0752`. [Desktop review](review-desktop.png) · [320 px review](review-mobile.png) · [Linked placement receipt](launch-receipt.png)

| Layout | Packboat launch | Completed Workbench execution | EF result |
| --- | --- | --- | --- |
| Shared primary | `eeeaec0e-b4e0-4ce5-9976-1109a9ab25a5` | `15kT7JuQc4t` | `Shared` matched all four enrolled primary modules with zero pending migrations. |
| Paired diagnostics | `e2c23572-27ba-463d-b7ec-d02458b84279` | `15kT834fli1` | `Shared` and `Diagnostics` both matched with zero pending migrations. The diagnostics database had both diagnostics module histories. |

Each workflow emitted its expected marker and had one exact execution row in the primary PostgreSQL database. Neither database carried the other layout's migration histories. The same paired container reopened both runs after a Packboat stop and restart. Missing assignments, the conflicting database target, an explicit assignment pointing to an unavailable connection, and a stale access revision were rejected. A modified approval ticket payload was rejected. The database remained empty through those review-only checks. The disposable containers, network and Workbench volume were removed. [Sanitized receipt](receipt.json)

## Guarded bootstrap qualification

The follow-up signed-in run refused bootstrap with an unlabelled bridge, a populated diagnostics database, and a database that became populated after review. All returned HTTP 409. It authorized the paired layout after independent inspection of the two empty databases on the isolated fixture. Workbench execution `15kUBwK59Xb` completed and was read back after a fresh sign-in. PostgreSQL contained one row for that exact execution. Scoped EF validation matched both named stores with zero pending migrations.

After stopping the bootstrap container, Packboat refused its restart with HTTP 409. The revised grant used `Validate` for a fresh shared-primary container with the same manifest and retained placement volume. PostgreSQL was already migrated. Workbench returned HTTP 503 with `shell_activation_failed` because its separate native `IdentityIamSqliteDbContext` still needed migration `20260918220310_Initial`. This historical control established the auxiliary SQLite prerequisite. The corrected deployment review now refuses an unprepared `Validate` grant before issuing a ticket. The guarded run cleaned up its disposable resources. The original signed-in runtime and restart receipt remains above. [Guarded bootstrap receipt](bootstrap-receipt.json) · [Pinned native Production migration policy](https://github.com/elsa-workflows/elsa-foundation/blob/57d791bd8a65a5d8045911487cdea2732eb5c2fd/src/apps/Elsa.Workbench/appsettings.Production.json)

## Architecture-approved auxiliary SQLite preparation

Architecture approved a pre-start handoff for disposable, placement-scoped qualification on 5 December 2026. The operator prepares a closed, schema-only SQLite file using the exact Workbench ARM64 manifest and Elsa CLI `4.0.0-preview.907`. The native tooling inventory enrolls Identity IAM, Identity Provider Configuration, Secrets, Studio Preferences, Distributed Command Transport and Distributed Placement in the auxiliary SQLite store. The preparation applies migrations, checks for required post-migration actions and validates that all six modules have zero pending migrations. It checks SQLite integrity, rollback journal mode and the absence of application rows. The vendor initializer owns the separate `/app/elsa-identity.db` OpenIddict store. [Pinned Workbench configuration](https://github.com/elsa-workflows/elsa-foundation/blob/57d791bd8a65a5d8045911487cdea2732eb5c2fd/src/apps/Elsa.Workbench/appsettings.json) · [Preparation fixture](../../../tests/workbench-sqlite-preparation.mjs)

The target grant can include `auxiliarySqlite` with `file` containing `id`, `revision` and `sha256`, alongside `imageManifest` and `toolSha256`. The authority places the prepared file at `sqlite/<hyphenless-id>/<revision>.db` beside the authority file, with mode `0600`. The existing placement grant and review bind that preparation to the organization, environment, placement, target and revisions. The labelled disposable bridge must contain only the approved PostgreSQL server before launch. The runner checks the immutable file and requires a newly created container without an existing destination or SQLite journal sidecars. It installs and reads back only `/app/elsa.db` with UID and GID `1654` and mode `0600`, records the verification and starts Workbench under its native Production profile with policy `Validate`. The grant excludes simultaneous PostgreSQL bootstrap. Ordinary replacement, auxiliary-store retention and recovery, and canonical resource reconciliation need separate qualification.

## Fresh Validate qualification

The 5 December 2026 run used the same `linux/arm64` manifest and the reviewed paired diagnostics layout. The runner verified the SQLite file at 21:39:52.853 UTC, started the fresh container at 21:39:53.141 UTC and observed healthy application HTTP readiness at 21:39:55.650 UTC. Docker reported zero restarts. The signed-in owner linked launch `300e9a3d-24d0-4a24-b182-26c079f3d8bd` to Development placement `efa8e768-087b-4a79-bd83-23d5372f6588`. Workbench initialized its own OpenIddict store. Confirmation refused a changed preparation file with HTTP 409. [Signed-in launch capture](validate-launch.png) · [Sanitized receipt](validate-receipt.json)

The signed-in `Write Line` workflow version `15kdkgu2Zpe` completed as execution `15kdkisQg8k` at 21:39:56.957 UTC with the expected marker. A new sign-in read back that execution and the earlier bootstrap execution `15kdisN1TZR`. Primary PostgreSQL held one exact row for each. Scoped EF validation matched the reviewed `Shared` and `Diagnostics` targets with zero pending migrations. The disposable container, network and retained placement volume were removed after the run.


## Review follow-up qualification

The owner reviewed `AutoMigrate` before disposable bootstrap and `Validate` with auxiliary SQLite preparation revision 1 before the fresh launch. Both policies were read-only review facts. The stopped bootstrap receipt showed the fresh-review requirement and omitted Restart. The owner confirmed using the keyboard. The review refused an unprepared `Validate` grant, a changed access file and a bridge with an extra active member. Confirmation refused a bridge or preparation file that changed after review. [AutoMigrate confirmation](automigrate-review.png) · [Validate confirmation](validate-review.png)

Fresh launch `d2b3cf3a-046b-43d0-bb28-1489a004efa1` reached application HTTP readiness at 22:43:44.623 UTC with zero restarts. On the same approved ARM64 manifest, signed-in execution `15kiJSUmUnu` completed with the expected marker. The fresh and earlier executions were readable, and scoped EF matched both reviewed PostgreSQL stores with zero pending migrations. After fixture cleanup, Docker confirmed the exact placement volume was absent. [Sanitized follow-up receipt](review-follow-up-receipt.json)
