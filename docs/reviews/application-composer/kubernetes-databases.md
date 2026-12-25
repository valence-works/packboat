# Use an existing database on Kubernetes

Open a saved application in **Applications**. Select **Kubernetes** and the database requirement on the canvas. Choose the endpoint and access level under **Database access**. If the list is empty, the namespace operator needs to supply a compatible grant for this version. Switching targets clears the selection.

Choose **Review deployment**. Check the namespace and each consumer’s endpoint, allocation and access before choosing **Deploy application**. Open the running service for the same details. The database and its credentials are retained when the application is removed.

![Inspect an application’s connection to the existing database](namespace-link.png)

[Choose access](namespace-assignment.png) · [Narrow review](namespace-review-mobile.png) · [Running application](namespace-running.png) · [Local design](../../product/decisions/0016-kubernetes-bindings.md)

## Set up the namespace

Follow the [local runner setup](kubernetes.md). The existing namespace operator owns MongoDB and its accounts. This pilot supports one database binding per service and one consumer per requirement. Multiple saved applications may use the same allocation with independent grants. A namespace must be dedicated to one workspace. Protect the runner and operator as trusted principals, since anyone who can create Pods can indirectly consume Secrets in that namespace.

1. Provision an existing MongoDB Service with type `ClusterIP` and TCP port 27017. Assign one stable allocation UUID per physical database. Use the same allocation UUID for a second endpoint to that database.
2. Issue a separate account in the admin authentication database for each grant. Restrict its role to the assigned database. Generate a fresh grant UUID. Create an immutable Secret named `pb-binding-<grant UUID, lowercase without hyphens>` with keys `USER`, `PASSWORD` and `DATABASE`. Keep this material in the namespace.
3. Put a JSON array in `data["bindings.json"]` on the existing `packboat-target` ConfigMap. Each entry carries the fields below. The [local fixture](../../../tests/kubernetes-bindings.mjs) builds entries directly from saved definitions and Service metadata.

| Field | Source |
|---|---|
| `id`, `allocation` | Grant and database UUIDs |
| `definition` | Exact saved reference with `id` and `version` |
| `consumer`, `image` | Service name and saved image object, including registry, repository and source manifest digest |
| `requirement`, `kind`, `binding` | Saved resource name, `mongodb` and the connection’s original prefix and scope, and its `connectionString` when the version has one |
| `access` | `read` or `readWrite` matching the actual account |
| `host`, `serviceUid`, `serviceVersion` | Service name, UID and resourceVersion in this namespace |

Changes to the marker invalidate outstanding reviews. A changed Service must be reviewed again with an updated grant. Keep Secret names immutable and never reassign one to another consumer. The runner verifies the grant and Service and injects Secret key references into the authorized Pod. It has no direct Secret read permission. The operator is responsible for matching the actual database, role and credential to the declaration. Kubernetes reports a missing Secret when the Pod starts.

## Change or retire access

For a compatible endpoint or credential change, issue a separate grant. Review and deploy the same version alongside the original. Check readiness and application behavior before removing the old deployment and retiring its account. If the replacement fails, remove that deployment and leave the original in place. This procedure requires that both copies can run concurrently. It does not roll back application writes.

Removing the grant blocks new deliveries and flags existing deployments. Revoke the actual account at MongoDB when access must stop. Removing the marker entry alone leaves the credential in running processes. Review stale records and remove unused Secrets as the namespace operator. Database provisioning, persistent mounts, automatic traffic switching and coordinated multi-application changes are outside this Kubernetes pilot.

## Results on the two targets

The [SQLite receipt](kubernetes-database-sqlite.json) comes from `8889c769720e587fec6c5d029322111924761f87`. Harbor Notes wrote a note that Reporting could read. Reporting’s attempted write failed and the note remained unchanged. Customer Portal saw an empty database, wrote a private note and left the shared data alone. The tests compared each service’s definition reference and image digest against the Docker deployment.

A replacement with a missing credential could not start. After restarting the runner, the original still served the note. Removing the failed deployment and reviewing a fresh grant moved the writer to another Service for the same database. Reporting read its next write. A subsequent change to the Service invalidated pending approval. Removing all Packboat deployments retained the operator’s database, both Services and the four provisioned Secrets until the harness removed the namespace. The original Docker containers and data remained unchanged.

The [SQL Server receipt](kubernetes-database-sqlserver.json) comes from `ef794eb851c007fb77406bef30af08165a22a782`. It repeated the database journey on a fresh cluster. The final UI at `cb4a11a` shows the endpoint and access level and clears the assignment on save. A new Customer Portal version required a fresh grant while the original still read its private note. Both assignments on the original Service disappeared from the eligible list after a Service change. The test checked the keyboard and narrow views and looked for the disposable credentials in the plan, receipts, Pod specifications, runner journals and application logs. The screenshots above are from this run.

The [separate relay receipt](kubernetes-relay-final.json) at `cb4a11a2d1918be615d64c4165e31e211a1179cf` covers the private DNS connection, workload-only secret, foreign Service collision, stale target refusal and a fresh read after runner restart. That same revision passed the quick single-image path and extension to three services on Docker. The SQLite database runs and relay runs are distinct.

## Repeat the local proof

With the [local prerequisites](kubernetes.md) available, run each check separately from the repository root. Set the Docker environment subnets as described in the [environment guide](environments.md) when necessary.

```sh
tests/local-kubernetes.sh Sqlite --shared-connections
tests/local-kubernetes.sh SqlServer --shared-connections
tests/local-kubernetes.sh Sqlite
```

The first two runs use independent portal databases, disposable clusters and local Docker deployments. Both targets deploy each saved application from the same manifest and digest. Each target has its own MongoDB fixture. No data is transferred between targets. The final command exercises the two-service relay, private DNS and a separate application secret.

The first database attempt stopped during fixture preparation. The local MongoDB image index lacked content for other platforms. The harness now transfers just the node’s platform through the loopback test registry. An early SQL Server test tried to select a grant after deliberately invalidating its Service. Packboat correctly withheld the grant. The repeat verified the saved-version boundary before invalidating both assignments on the Service. The cluster uses a dedicated network and kubeconfig. The runner receives a short-lived namespace token, with no right to read Secrets or manage roles. No live cluster is contacted.
