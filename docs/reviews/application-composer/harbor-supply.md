# Harbor Supply on two local targets

This walkthrough uses standalone Pods. For the same saved version with managed Deployments, private registry pulls, traffic checks and automatic Pod replacement, use the [managed walkthrough](managed-kubernetes.md).

A deployment manager starts with a working Docker application and a saved version. They want to try that version in an existing Kubernetes namespace, see what changes before approving it, and keep the original running.

## Interaction sketch

1. Open a saved version and change the target beside its name. Keep the same service cards, logical database, sockets and broker connections. Show missing target assignments where the manager can resolve them. Clear deployment-only values on a switch. Leave the version and running deployments untouched.
2. Select the database on the diagram. Show its consumer, required access and the namespace operator's eligible grants. Explain unavailable access. Keep secrets out of the editor. Wait for access checks and retain the draft on errors. Keep the quick Docker and manual paths available.
3. Review the saved version, target, images, internal addresses, created services and retained database. Go back or explicitly deploy. A changed catalog, namespace or grant requires a fresh review. Keep the existing runner and the owner's namespace boundary.
4. Verify the same workload digests on both targets, distinct databases, a persisted order and matching MQTT event on each. Check both removal directions and retained operator resources. Exercise keyboard and narrow screens, using a disposable cluster and local browser only.

Keeping one graph makes differences visible without asking someone to import a second application. A deployment is a separate instance. This pilot neither copies data nor provisions a database from Packboat.

## Try it locally

Use the repository's [local test prerequisites](../../../README.md#exercise-the-first-slice), Chromium, Docker, kind and kubectl. Make sure kind and kubectl are on your PATH. Have the [pinned node image](../../../tests/local-kubernetes.sh) and the sample images available locally. Run from the repository root with two unused subnets. Use a disposable workspace and test data.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run build
PACKBOAT_TEST_KIND_SUBNET=10.228.218.0/24 PACKBOAT_PILOT_SUBNET_SERVICES=10.239.94.0/28 \
  tests/local-kubernetes.sh Sqlite --catalog-composer --keep-preview
```

Open the printed **Harbor Supply preview** URL in a private browser window. Sign in with the local `pilot-owner` development account. The preview creates an isolated workspace with one saved application and two running deployments.

- Open **Applications** to switch between the two instances. Both have a **From version 1** link. Select it, then use **Deployment target** to compare the same diagram on Docker and Kubernetes.
- On Kubernetes choose **documents · server** and select **primary-store · Read and write** under **Database access**. Review the three Pods, the broker's private address and the existing database. Go back to editing to leave both deployments alone. **Deploy application** creates another deployment, with its own broker and access to the selected allocation.
- Open each target's Order Desk and Dispatch Board from the links printed by the harness. Submit a different product on each desk. Reload the desk and compare the order number with the matching board. The databases are separate. No order history is copied between targets. The sample MQTT broker permits anonymous access. Use disposable local data only.
- The Kubernetes links are loopback-only test forwards to the sample Services. They stop when the corresponding workloads or the test harness stop. The runner receives no port-forwarding permission. The operator fixture refreshes its short-lived runner token while the preview is active.
- Stop the harness with Ctrl+C. Its disposable namespace, cluster, test registry and sample containers are removed. A new run creates new addresses. The preview uses its own kubeconfig and leaves the current kubectl context alone.

## What changes with the target

| Saved in Harbor Supply v1 | Local Docker | Local Kubernetes |
| --- | --- | --- |
| Order Desk, Dispatch Board and Mosquitto with pinned images | Three service containers on a private network | Three Pods with private Services for connected ports |
| Order Desk needs read and write access to documents | The pilot creates a private MongoDB container | The namespace operator supplies an existing MongoDB allocation and credentials |
| Both clients use the same MQTT broker | The Docker deployment's broker address | The Kubernetes deployment's broker address |
| One diagram with three logical connections | Docker review shows container and storage choices | Kubernetes review shows the namespace, internal addresses, grant and retention |

The runner uses its configured namespace. The portal checks the resolved services against the workspace image descriptions before issuing a review. The review is tied to the catalog revision. Matching a requirement never grants database access. A new saved version needs its own operator grant.

The pilot assumes compatible target platforms, public or preloaded images and a saved version without storage mounts on Kubernetes. The fixture preloads the reviewed images and supplies MongoDB. The runner creates individual Pods. There is no automatic replacement for a deleted Pod. Removing the application keeps the operator's database while the test cluster exists. Stopping the entire preview destroys that disposable cluster.

## Local verification

Product and tests at `6be27e7eee066f7a8f83f072f956cda5c8b3594c`. Run the full Harbor Supply demonstration without `--keep-preview` to include removal, redeployment and cleanup. For a second run alongside the preview, choose two other unused subnets.

```sh
PACKBOAT_TEST_KIND_SUBNET=10.228.217.0/24 PACKBOAT_PILOT_SUBNET_SERVICES=10.239.91.0/28 \
  tests/local-kubernetes.sh Sqlite --catalog-composer
```

[Diagram and assignment](supply-cluster.png) · [Kubernetes review](supply-review.png) · [390-pixel review](supply-narrow.png) · [Both deployments ready](supply-running.png)

The [browser and runtime test](../../../tests/harbor-supply.mjs) compares the saved reference and both the source and platform digests for each workload. It checks the deployed Pod image references and verifies that automatic service account token mounting is disabled. It searches the review, receipt, observed state, Pod specifications and portal and runner logs for the fixture database passwords.

### Results

The [sanitized local receipt](harbor-supply.json) records the definition, two deployments, three workload digests and order IDs from SQLite run `sqlite-8MQxLc`. Its namespace and identifiers belong to the completed test. Each interactive preview gets fresh identifiers.

| Check | Observed result |
| --- | --- |
| Save once and switch targets | The browser reopened v1, compared sockets and three wires and cleared deployment assignments on each switch. The two reviews had the same saved reference and image digests. |
| Review and access | The selector offered only the eligible grant. Direct submission of the read-only grant failed. A descriptor edit invalidated the approval. A fresh review rejected the incompatible MQTT contract before any Pods were deployed. |
| Place orders | Docker persisted a Brass compass. Kubernetes started with an empty database and persisted a Sailcloth tote. Each board received its local event with matching ID, product and timestamp. Reload and direct reads confirmed the MongoDB writes. |
| Remove and redeploy | Removing Kubernetes left both Docker reads intact. Redeploying v1 against the same namespace allocation recovered the tote. After Docker removal, Kubernetes persisted Harbor coffee and delivered its event. The operator's database survived both application removals. |
| Cleanup | The harness removed its cluster, network and kubeconfig and exited successfully. A separate preview stayed running. |
| Preview | A fresh browser sign-in opened v1 directly. The reviewer selected the read/write grant, reviewed and backed out. Both deployment tabs displayed Ready, with the selected target named in the heading. Both pairs of local order endpoints returned matching IDs. |

The focused Docker regressions also passed. `--application-composer` (`sqlite-tFBClh`) covered single-image deployment, hidden secrets, extending a running application, peer reads, outage, recovery and removal. `--guided-composer` (`sqlite-SQIbBg`) exercised Harbor Notes on MongoDB and live and retained QoS 1 delivery on Mosquitto and EMQX.

An initial attempt lacked the Playwright browser. After installing Chromium, a run completed the application assertions but the shell wrapper exited 127 after a script edit during that run. A fresh run of the complete command passed with exit 0. The final target label was also checked in a separate signed-in browser. The full database matrix, remote clusters and production operation were outside these focused local checks.
