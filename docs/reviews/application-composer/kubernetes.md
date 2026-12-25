# Running a saved version on two local targets

This guide covers the default standalone Pod mode. For service recovery, private image pulls and operator-configured non-loopback HTTPS access, see [managed Kubernetes](managed-kubernetes.md).

A deployment manager can open a saved application without persistent mounts and choose **Deployment target → Kubernetes**. The first target stays selected until explicitly changed. Changing target clears deployment secrets, volume names and server choices. Review the namespace, version, private addresses, images and readiness checks. Choose **Deploy application** to create a second deployment. Both deployments appear under **Applications**. Removing one preserves the other.

![The same application ready on Docker and Kubernetes](kubernetes-running.png)

[Review](kubernetes-review.png) · [Narrow review](kubernetes-review-mobile.png) · [Local result](kubernetes-result.json) · [Decision](../../product/decisions/0010-kubernetes-runner.md)

## Operator setup

Only the development runner has cluster access. Leave `Runner:Kubernetes` absent to use Docker alone. The local pilot requires a dedicated namespace for one workspace on a numeric loopback HTTPS API. Configure these runner keys under `Runner:Kubernetes`.

| Key | Value |
|---|---|
| OrganizationId | Workspace GUID |
| Namespace | Existing, dedicated namespace with an operator-created `packboat-target` ConfigMap |
| Platform | `linux/arm64` or `linux/amd64` |
| Server | HTTPS loopback origin of the API server |
| CaFile | Absolute path to a PEM CA certificate |
| TokenFile | Absolute path to a readable, short-lived service account token. The runner reloads it on each call. |

Use a namespace Role granting get/create/delete on Pods and Services, create/delete on Secrets and get on the specific `packboat-target` ConfigMap. Keep the namespace isolated from other workloads and credentials. A principal that can create Pods has substantial access within the namespace, including the ability to mount Secrets. Operators rotate the token independently. The [test setup](../../../tests/local-kubernetes.mjs) uses a separate test-only operator identity. The portal and workloads never receive the runner token.

The [adapter](../../../src/Portal/KubernetesTarget.cs) resolves authorized manifests for the configured platform, protects the plan for the signed-in actor and workspace for 15 minutes, and rechecks the grant and destination. The [runner](../../../src/Runner/Kubernetes/KubernetesTarget.cs) checks the ConfigMap UID again, records object UIDs locally and creates resources in dependency order. A changed marker invalidates a review. The marker contains no credential. Object creation order does not guarantee application readiness.

Each Pod has service account token mounting disabled. Its variables come from an immutable Secret when needed. Services have no public listener. Cluster-internal DNS and scoped settings do not enforce traffic isolation. Inspect the selected deployment for the address and observed HTTP readiness. A failed operation can be removed and reviewed afresh. A missing creation acknowledgement requires manual reconciliation. The runner refuses to delete a replacement by name alone.

## Reproduce locally

Build the [normal test prerequisites](../../../README.md#exercise-the-first-slice), put kind, kubectl and Docker on the path and cache the [pinned kind node image](../../../tests/local-kubernetes.sh). Run `tests/local-kubernetes.sh Sqlite` in the repository root. The script creates an isolated cluster, kubeconfig and Docker network. An existing operator configuration in the test directory stops the script. It never uses the current kubectl context. Set `PACKBOAT_TEST_KIND_SUBNET` and `PACKBOAT_PILOT_SUBNET_SERVICES` to unused subnets if necessary. A custom kind Docker bridge is experimental. The disposable registry serves the same digest to both runtimes. The fixture preloads that digest in the node because a host loopback address belongs to a different machine from inside the node.

The signed-in browser proof deploys v1 after saving v2, reads the provider through the consumer, checks secret isolation, restarts the runner, repeats the read and removes the Kubernetes deployment. It then verifies the original Docker service is still answering. The UI check waits on the selected deployment's status. Earlier evidence waited on either target and showed a transient startup warning.

## Observed on 22 December 2026

The local SQLite run on macOS ARM64, Docker on OrbStack, kind 0.30.0 and Kubernetes 1.33.4 passed. It rejected stale destination and cross-target approvals, checked account permissions, and recovered from an intentional Service collision by removing only confirmed objects after a runner restart. The previously existing Service survived. The script removed the test namespace, cluster, credentials and dedicated network. No production cluster was used.

The first standalone harness run failed before Kubernetes execution. Its restrictive file creation mask made the relay source unreadable by the image's unprivileged user. The fixture now sets the copied source mode explicitly. The repeat passed with the restrictive mask intact.

The [SQLite result](kubernetes-result.json) and first runner module are in `8818b50`. After the database allocation changes, `tests/local-kubernetes.sh SqlServer` passed on product revision `90f79f08a899142bd5d63a2e9d1e22b4a00e373b` with a fresh kind cluster. The [SQL Server result](kubernetes-sqlserver.json) records the same relay digest, a new workspace and independent deployments. Both passes exercised service discovery, runner restart, scoped secrets, stale review rejection, failure cleanup and continued Docker reads. SQLite and SQL Server were Packboat's own stores. The relay workload was stateless in both cases.

## Limits

Local, existing targets only. Kubernetes accepts saved workloads with public or preloaded images and numeric user IDs or the image default. A [database assignment](kubernetes-databases.md) can use an existing MongoDB Service and operator-owned access grant. Standalone Pods preserve explicit restart policies. There is no automatic replacement of deleted Pods, external routing, storage provisioning, private pull credential distribution or managed database provisioning. Changes to operator grants use separate reviewed deployments. The coordinated Docker rollout workflow remains specific to Docker. The original preview and release environments are unchanged.
