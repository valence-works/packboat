# One place to understand application inputs

A designer needs to know what a workload provides, what it needs and which choices are still open. An operator needs to review the same facts before granting access.

* **Design** — Start with a registry image or inspect an application requirements file. Use the same input summary in the service inspector and on the requirements path. Describe an unmodified image through the owner catalog. Keep raw variables for manual configuration. Show a setting's name, help, type and declared image default. Editing creates an override. Reset omits it. Secrets are deployment inputs.
* **Deploy** — Keep the file selected while choosing a placement. Report unsupported semantics, missing access and incompatible images explicitly. A preview is informational. Only an authorized review can enable deployment. Preserve the existing runner and operator checks. Show connection sharing and per-consumer overrides before confirmation.
* **Operate** — Reopen the receipt with the reviewed source and the actual assignments. Keep disconnected or uncertain states explicit and allow refresh.

A separate editor for each ecosystem would duplicate validation and invite conflicting configuration. Use adapters with a shared internal view instead. Keep image identity, manifest identity and operator approval distinct. Never infer a host setting from a package name. A file cannot grant access or install a provider.

Check with the two real shared and split exports, an independent descriptor, a manual image and broker matching. Verify keyboard operation, narrow layouts, empty and invalid inputs, stale approvals and the absence of secret values in saved versions and receipts. No cloud changes.

## Try it locally

[Applications](inputs-applications.png) · [Service settings](inputs-typed.png) · [PostgreSQL review](inputs-review.png)

* **Applications → New application**. Select **Order Desk**. If the inspector asks for a provider, choose **Back to service**. Expand the workspace descriptor to inspect its requirements and offers. Change **Worker threads** to 2, then reset it. Add a description for another image through **Image catalog**.
* **Deploy → Import requirements**. Compare the [shared file](../requirements-import/application-requirements.json) and the [split file](../requirements-import/split-requirements.json). Both name the same image. Only the latter assigns Decisions to a second logical connection. Select the shared file, choose an open local placement and review the physical assignment. Cancel preserves the selection. Only **Deploy application** starts the workload.
* **Operate → View deployments**. Inspect the result or revisit the placement from Applications. The combined preview authorizes the shared example. The split example needs an additional operator assignment for deployment.

## Scope of the implementation

[ServiceMetadata](../../../src/Persistence/ServiceMetadata.cs) is an internal view of the inputs. The ACS reader preserves the supplied document's byte digest, plan, mapping and per-consumer selection. [Catalog descriptions](../../../src/Portal/ComposerCatalog.cs) identify the exact registry, repository and digest and declare a service's requirements, interfaces and settings. The two paths share [one input summary](../../../src/Web/src/runtime/ServiceInputs.tsx). A deployment receipt records the reviewed source. Changing a description leaves the image untouched.

An owner can declare string, integer and boolean settings with help text. Values use environment variable strings. A documented default means that the image handles omission. Explicit false and zero remain overrides. Secret settings require protected string inputs and cannot declare defaults. Saved versions retain the secret slot only. The server validates declared inputs on save and on deployment review. Manual images retain their ordinary variables and connections.

File import supports ACS pilot-1, one immutable target and deployment-time read-write PostgreSQL persistence. The portal filters open placements by image. Only the existing trusted adapter and operator grants can approve a plan, mapping and database assignment. The pilot adapter handles the primary and secondary bindings. An import does not create a reusable canvas version or automatically discover arbitrary CShells settings. No new public file format, mandatory sidecar or Dapr dependency was introduced.

## Local checks

The product revision is `368f8ef`, based on the integration of `e660185` and `0ce7a76` at `78e8b19`. The ACS runtime witness used `50a83ea`. The Docker and kind runs used Linux ARM64. The final web build also loads review styling when Applications is opened directly. A signed-in Chromium session checked that path, cancel, both files, narrow-screen layout and editing and resetting a setting.

| Exercise | Observed result |
| --- | --- |
| Service metadata and existing OCI checks | Distinct manifest identities, required and protected inputs, boolean and integer checks, malformed files, manual fallback and existing registry checks passed. |
| Signed-in ACS import | Purchase Approval ran against separate local Development and Staging databases. Data remained isolated and readable after restart. Changed bytes, stale grants and repeat approvals were refused. |
| Split requirements | The browser showed the explicit Decisions override. The separate headless pilot recovered the original deployment after an unavailable store, changed only Decisions, retained four workflow executions on the primary and verified readback after restart. |
| Manual and described relay | The same image first ran with manual inputs and later with a separately authored descriptor. Explicit false survived save. A protected token stayed out of saved inputs and receipts, and the live service accepted it. |
| Guided composer | Harbor Notes read and wrote MongoDB. Mosquitto and EMQX each delivered and replayed a retained QoS 1 message. Incompatible providers were refused. |
| Harbor Supply | A version reopened with the typed override, deployed on local Docker and a disposable kind cluster, and persisted and delivered orders independently. Removing either deployment left the other functional. The cluster was deleted. |

The initial Docker network allocation failed because the default pool was full. Dedicated private subnets allowed the checks to run without pruning other networks. A relay test initially expected readiness without defining a probe. It passed with an explicit HTTP check. No managed cluster, live staging or public registry publication was exercised.

## Reproduce

Use the [local import prerequisites](../requirements-import/README.md#reproduce) including the absolute `ACS` and `RIVETLINE_REQUIREMENTS` paths and the [catalog prerequisites](catalog.md). Run from the repository root with the web client and release pilot built. For the Kubernetes run install kind and kubectl and cache the node image pinned in the script.

```sh
dotnet run --project tests/OciRegistryChecks
npm --prefix src/Web run test:e2e -- Sqlite --requirements-import
python3 -B tools/RequirementsPilot/reconfigure.py "$ACS" "$PWD/.artifacts/split.json" "$PWD/docs/reviews/requirements-import/split-requirements.json"
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
npm --prefix src/Web run test:e2e -- Sqlite --guided-composer
tests/local-kubernetes.sh Sqlite --catalog-composer
```

For an interactive Docker preview with the catalog and two empty local placements, run the following command and leave it running. Open **Applications** in the printed workspace. Stop the process with Ctrl+C to clean up the fixtures.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --catalog-composer --requirements-import --keep-preview
```
