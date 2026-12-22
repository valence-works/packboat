# Shared database connections on local Docker

A workspace owner can update the private hostname used by several applications without moving the data. The [connection decision](../../product/decisions/0014-shared-connection-endpoints.md) restricts the choice to two verified names for one workspace server. Each consumer still uses its own database account.

## Try it locally

1. Choose a [named Docker environment](environments.md). In **Resources**, select it and create a workspace MongoDB server such as `team-data`. The first deployment requires a workspace owner to approve the Docker association.
2. Open a saved application version with a database requirement, select the same environment, then assign the running server and deploy. Packboat gives this consumer a private database. Another consumer can use the same server and have a separate private database.
3. To share the first database, open **Resources**, select the environment and choose **Grant read-only access**. Choose the database and exact saved version, service and requirement. Open that version and assign the server and existing allocation. Review the read-only access before deploying.
4. Open **Resources → Shared connection** on that server. Set the writer and reader to **Follow**. Set an independent application to **Override** with the original name. Review and choose **Save selection**. No container needs to change when the effective values match.
5. Select the second name under **Shared endpoint** and choose **Review change**. Verify the environment, changed and unchanged services, access roles, allocation IDs and images. **Apply to affected services** recreates only the followers. Their loopback ports can change. Verify the data through the applications.
6. **Pin** keeps a particular approved revision. **Reset** returns an override or pin to Follow. **Original endpoint** uses the initial server name independently of future changes. Each choice takes effect after review. Cancelling leaves the last approved selection intact.

[Choose service inputs](connection-editor.png) · [Review on desktop](connection-review.png) · [Review at 390 px](connection-mobile.png)

## Verification and limits

Packboat checks the server launch, ownership labels, retained volume claim, actual mount, Docker engine and private bridge. The runner inspects the bridge participants to require that both names identify only that server. It checks again before the replacements and commit. This relies on a trusted local Docker daemon and a Docker version that reports endpoint DNS names. The normal workflow never accepts a free-form hostname.

A server in Local stays in Local. A named environment has its own resources and grants. An input bound to a different allocation, database or server needs a separate operation. Workspace credentials, deployment aliases and storage assignments stay out of saved application versions. Automatic replacement is limited to stateless HTTP services with a readiness check, no attached volume and no dependent services. The pilot uses one managed database binding per consumer.

The local Docker tests use disposable organizations, registries, containers, networks and volumes. The environment called Staging in the screenshots is a temporary local test environment. No live staging infrastructure is involved.

## Reproduce

After the repository's normal web and .NET builds, run the signed-in checks from the repository root with the approved images available locally. Reserve non-overlapping Docker subnets if the daemon has exhausted its default bridge pool.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --shared-connections --database-grants
npm --prefix src/Web run test:e2e -- SqlServer --shared-connections
```

The [shared connection check](../../../tests/shared-connections.mjs) starts with the [saved version exercise](../../../tests/saved-resource.mjs). The additional [grant regression](../../../tests/database-grants.mjs) covers Local separately, including live revocation, different removal orders and retained data.

## Local evidence · 22 December 2026

Product revision `f7a667a0507d1da1b3941399ec140d7f1db60df9` ran on macOS arm64 with local OrbStack and Linux arm64 containers. SQLite and SQL Server are Packboat's two portal stores. The three workloads accessed real MongoDB on each run.

| Application | Selection | Observed outcome |
|---|---|---|
| Harbor Notes | Follow | Read the original record through the new endpoint and wrote another record. Same allocation, scoped account and image digest. |
| Reporting | Follow | Read the original record, saw the new write after a runner restart and was denied a write. Same read-only grant and image digest. |
| Customer Portal | Override | Same container, port and original endpoint. Only its private record was visible. |

The [SQLite receipt](connection-sqlite.json) and [SQL Server receipt](connection-sqlserver.json) record the two endpoint changes and one unchanged service. Opting in, pinning and resetting to the same effective name caused no recreation. The tests compared each full binding before and after the switch. No account was reprovisioned. A matching reader grant was absent from Local. A stale selection, an unverified hostname, a missing volume claim and a second container with the same DNS alias each blocked the operation. Restoring the claim and removing the duplicate allowed a new review. A repeat with identical inputs offered no action.

Test-only revision `b3831e70a6975a20248ee977da6b67debe159ae2` repeated the SQLite journey and added a [grant change between review and approval](connection-grant-revoked.json). After the successful switch, the owner reviewed a switch back and revoked Reporting's grant. Applying that review returned HTTP 409. The catalog revision stayed fixed and all three container IDs were still running. Reporting's data request returned HTTP 503. Harbor Notes kept the approved alias and Customer Portal kept its override. The extra denial check ran on SQLite only. The signed-in browser exercise used Enter to open the resource, grant and connection controls and checked the review for horizontal overflow at 390 px.

On `f7a667a`, the separate [Local grant regression](connection-grants.json) denied cross-database reads and unauthorized writes, exercised both removal orders and left two records with zero scoped users. The SQLite [ordinary setting](connection-ordinary.json) and [issuer revocation](connection-issuer.json) checks passed in another disposable workspace. Failed readiness on the second consumer restored the original containers while the old setting was safe. A revoked credential stayed blocked through failure and interruption until a reviewed replacement succeeded. These are separate exercises. A combined rollout with a change of approving owner during execution remains open.

The single-image regression extended a running deployment to three services, verified both peer responses and recovered from an outage. The [isolated Kubernetes regression](connection-kubernetes.json) deployed the same saved stateless application to Docker and kind, confirmed an unchanged digest, private DNS read, a scoped Kubernetes Secret, restart, stale destination refusal, failure cleanup and the continued Docker response. The temporary cluster was deleted. This check covers the stateless pilot. Managed MongoDB storage, allocation grants and endpoint changes on Kubernetes remain open.
