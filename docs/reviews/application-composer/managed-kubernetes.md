# Harbor Supply in a private Kubernetes namespace

23 December 2026 · [Decision](../../product/decisions/0017-managed-kubernetes.md) · [Local receipt](managed/harbor-supply.json) · [Browser and runtime test](../../../tests/harbor-supply.mjs)

Harbor Supply v1 uses Order Desk, Dispatch Board, Mosquitto and a logical MongoDB database. Deploy the same version on Docker and Kubernetes. Each deployment gets its own broker and database assignment. Changing the target leaves both the diagram and running deployments intact.

## Try it locally

Use the [local prerequisites](../../../README.md#exercise-the-first-slice), Chromium, Docker, kind, kubectl, OpenSSL with `-addext` and `htpasswd` with bcrypt support. Cache the [pinned kind image](../../../tests/local-kubernetes.sh), `registry:2` and the [sample prerequisites](harbor-supply.md). The host must be able to reach the kind node IP on its private Docker bridge. This was tested with OrbStack. Choose two unused, non-overlapping subnets. The managed test expects a 10.x.x.0/24 bridge and reserves address .29 for the registry.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run build
PACKBOAT_TEST_KIND_SUBNET=10.228.221.0/24 PACKBOAT_PILOT_SUBNET_SERVICES=10.239.101.0/28 \
  tests/local-kubernetes.sh Sqlite --catalog-composer --managed-kubernetes --keep-preview
```

Open the printed **Harbor Supply preview** link in a private window. Use the local pilot owner account. The preview has already deployed v1 twice.

1. Choose **Kubernetes** under **Deployment target**. Select **documents** on the canvas and choose **primary-store · Read and write**. Check **Keep services running on Kubernetes**. This affects this deployment only. Use it for long-running services that can safely restart.
2. Select **Review deployment**. Check the namespace, CPU and memory, the three images, their pull method, and which database will be retained. Choose **Back to editing** to leave the existing deployment alone. **Deploy application** creates another deployment, which can use the same database.
3. In **Applications**, switch between deployments. Open the two URLs printed for one target, Order Desk first and Dispatch Board second. Place an order. Refresh the desk and find the same ID on the board. The other target should have its own history.
4. Stop the preview with Ctrl+C. Operator port forwards are loopback-only and temporary. Omitting `--keep-preview` runs the full removal and redeployment checks, saves evidence under `.artifacts/tests` and tears down the disposable cluster. Retention covers application removal within the namespace. Deleting the test cluster also deletes its test data.

[Diagram and assignment](managed/supply-cluster.png) · [Review](managed/supply-review.png) · [Narrow review](managed/supply-narrow.png) · [Both deployments ready](managed/supply-running.png) · [Failed pull](managed/managed-pull-denied.png)

## Configure an existing target

Only the [runner module](../../../src/Runner/Kubernetes/KubernetesTarget.cs) talks to Kubernetes. The operator owns the cluster, namespace, registry access, network controls and database. The runner takes its endpoint only from operator configuration. Keep a dedicated namespace for one trusted workspace. A principal that can create Deployments can indirectly mount namespace Secrets even without Secret read access. Do not mix unrelated credentials or tenants here.

Leave `Runner:Kubernetes` absent for Docker only. The [original standalone Pod mode](kubernetes.md) remains the default when configured. For managed mode, set the following runner keys under `Runner:Kubernetes`.

| Key | Operator value |
| --- | --- |
| `Managed` | `true` enables managed workloads and a non-loopback HTTPS API. |
| `OrganizationId`, `Namespace` | Workspace GUID and existing dedicated namespace with the operator's `packboat-target` ConfigMap. |
| `Server`, `CaFile`, `TokenFile` | HTTPS API origin, absolute path to the PEM CA and absolute path to a rotating short-lived bearer token. The runner reads the file on each request. No kubeconfig or cloud login is needed in the portal. |
| `Platform` | `linux/amd64` or `linux/arm64` matching available nodes. Review checks image compatibility. Scheduling still depends on available nodes and quota. |
| `PullSource` | Optional ID of one authorized private OCI source. Match the workspace, registry and repository scope in [Oci:Sources](../../../src/Persistence/OciSources.cs) on the portal and runner. A private registry resource must also be authorized for portal inspection. |
| `PullSecret` | Optional name of an existing namespace registry Secret for this source. Omit for cluster-managed pulls. Packboat never copies a registry password into the application or a workload variable. |
| `Mirror` | Optional node-reachable registry hostname with optional port for that source. This is required for a loopback source. Only the host changes. The repository and platform digest must be identical. |

The [test setup](../../../tests/local-kubernetes.mjs) separates the operator from the restricted runner. Give the runner these namespace permissions. Its identity must also be able to request a [SelfSubjectAccessReview](https://kubernetes.io/docs/reference/kubernetes-api/definitions/self-subject-access-review-v1-authorization/) for its own permissions.

| Resource | Verbs |
| --- | --- |
| ConfigMap named `packboat-target` | get |
| Deployments, Services and NetworkPolicies | get, create, delete |
| Pods | list |
| Secrets | create, delete |

Create `packboat-isolation` with an empty Pod selector, policy type `Ingress` and no ingress rules. Packboat adds policies allowing each declared caller to reach its provider on the selected TCP port. The operator must separately allow access to the existing database and set up [the Service, accounts, immutable credential Secrets and version-specific grants](kubernetes-databases.md). Check other policies and the CNI. [Kubernetes NetworkPolicies are additive](https://kubernetes.io/docs/concepts/services-networking/network-policies/). Seeing a deny policy does not prove isolation. This pilot does not restrict egress.

## Review and recovery

Reviews expire after 15 minutes. A change to the catalog, runner profile, namespace marker, isolation policy or bound Service requires a new review. The portal checks the image against the requested platform. [Node pull access](https://kubernetes.io/docs/concepts/containers/images/) is tested at startup. When a pull fails, inspect the service and digest, have the operator correct access, remove the failed deployment and review again. Closing the browser does not interrupt a confirmed deployment. If creation was interrupted with an unknown result, reconcile the object before removal. Cleanup checks the recorded object UID.

Each long-running service receives one replica with a Recreate strategy, 100m CPU and 128 MiB memory requested, 500m CPU and 512 MiB limited. Packboat observes Deployment progress and Pod readiness, including HTTP probes where declared. It reports pull failures, unavailable inputs, unschedulable Pods, restart loops and blocked rollouts. A healthy Pod alone does not establish that business traffic works. Test an order end to end. Automatic Pod replacement does not provide high availability, message replay or durable local storage. Use an existing database for durable data. Jobs, persistent mounts and public routes are outside this pilot.

## Local results

Product and tests at `761de811900f1967a4c4101ffaa2e042f48b9ad6` on macOS ARM64, OrbStack, Docker 29.8.2, kind 0.30.0 and Kubernetes 1.33.4. Packboat used SQLite. All workload publication and deployments stayed local. No Azure service was accessed.

| Check | Observed result |
| --- | --- |
| [Managed Harbor Supply](managed/harbor-supply.json) · `sqlite-FnBAoy` | Both targets used v1 with the same three workload digests. Both persisted orders through MongoDB and delivered matching MQTT events. The test exercised keyboard navigation and a 390 px review. |
| Access and review | Missing controller permission, absent isolation, changed policy, unconfirmed restart override, incompatible platform, read-only database access, stale catalog and an incompatible broker all prevented the affected review or deployment. |
| Private pulls | An isolated [TLS registry](../../../tests/managed-namespace.mjs) rejected anonymous access. The cluster identity without credentials produced a visible pull failure. Supplying an existing namespace pull Secret succeeded without preloading the three workload images. The fixture supplied MongoDB separately. |
| Traffic and recovery | The undeclared Order Desk → Dispatch Board TCP call timed out. Declared MongoDB and MQTT traffic worked. Deleting the Order Desk Pod produced a new ready Pod with the same pinned image. It read the existing order and published a new one. Observation survived a runner restart and detected removal and restoration of the ingress baseline. |
| Independent cleanup | Removing Kubernetes left Docker responsive. Reapplying v1 recovered both Kubernetes orders. Removing Docker left Kubernetes able to persist and deliver another order. The harness removed its cluster after the run. |
| [Standalone Harbor Supply](managed/standalone-supply.json) · `sqlite-3vNBpA` | With managed mode off, the original Docker and standalone Pod journey passed on another cluster. Both targets persisted and delivered orders. Removing either target preserved the other. |
| [Standalone regression](managed/standalone-relay.json) · `sqlite-ctJSpF` | Original relay, saved versions, private DNS, secret isolation, runner restart, stale approvals, partial cleanup and continued Docker reads passed. |

Early runs exposed a registry TLS configuration and node trust issue in the test harness. A later assertion assumed the first order remained at the top after placing a second one. The final test compares both retained IDs. A separate interactive run, `sqlite-MNcZ9F`, reached both Ready states and stopped before the removal tests so it could be used for a walkthrough.

## First AKS check after approval

1. Confirm the existing private namespace, connectivity, rotating runner identity, admission rules, network policy enforcement, node architecture and capacity with its operator. Check the actual grants and repeat an allowed and denied traffic test.
2. Verify portal access to the approved image digests separately from [AKS access to ACR](https://learn.microsoft.com/en-us/azure/aks/cluster-container-registry-integration). Test the kubelet identity with the registry's permission model and no pull Secret. Successful identity-based pulls remain unverified. Confirm the sample images support the target architecture before any transfer.
3. Use disposable data, a private database assignment and a reviewed broker configuration. The sample broker allows anonymous clients. Restrict its use to an isolated test. Repeat order delivery, Pod loss, runner restart, removal and retained data checks before considering wider use.

Live cluster access, publishing, provisioning, spending, public endpoints and release changes remain outside the local milestone.
