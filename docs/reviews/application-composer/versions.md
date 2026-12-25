# Reusing a Packboat application

A version saves the design without deploying it. **Deploy…** saves it first when it changed. The [architecture decision](../../product/decisions/0009-application-definitions.md) describes how this relates to Score and ACS.

1. Open **Applications → Deploy an image** or **New application**. Inspect the image for each service. Choose the ports, settings, connections and mount paths you need. Mark sensitive settings **Secret**. Anyone with workspace deployment access can read ordinary saved settings.
2. For a database, choose **Add resource**, then **Choose the server at deployment** and a provider. Name the requirement, for example `documents`. You can also start with a server selected. The actual server and its credentials stay out of the saved version.
3. Choose **Save version**. You can keep editing. **Applications** shows the newest saved version, with older ones under **Earlier versions**.
4. Open the application and choose **Deploy…**. Pick where it should run and supply each secret, volume and server listed under **Still needed**. A MongoDB requirement can use a compatible running workspace server or a dedicated server. Review the resolved images, startup order, resources and settings before deploying.
5. Saving structural edits appends a version. If someone else has already saved a newer version, your current edits stay on screen. Only the latest version accepts another revision. An earlier version can still be reviewed and deployed with its original image pins.

![A named database requirement waiting for a deployment assignment](version-resource.png)

[Saved versions](version-list.png) · [Editor](version-editor.png) · [Mobile](version-mobile.png) · [Deployment review](version-review.png)

## What is retained

| Owner | Information |
| --- | --- |
| [Version store](../../../src/Persistence/ApplicationDefinitions.cs) | Organization, stable definition ID, version number, creation time, service names, source manifest digests, ordinary defaults, secret names, endpoint and storage requirements, connections and resource names and types. |
| [Deployment review](../../../src/Portal/LocalDockerTarget.Definitions.cs) | The server loads the selected version. Only declared input slots receive values. The Docker adapter checks registry access, resolves the pinned manifest for this platform and checks the selected server, settings and volumes through the existing review path. |
| [Running application](../../../src/Persistence/ContainerApplications.cs) | The protected approval pins the version and resolved choices. The receipt links back to the source version. Runtime reconfiguration and extension are independent of the version history. |

Versions can be saved by workspace owners and members with build access. Requests use the existing membership and CSRF checks. A composite primary key prevents competing appends from overwriting each other. Saving a new version cannot replace an existing deployment. Ordinary settings are intentionally reusable. Only secret names survive reloading the editor.

## Local verification

From the repository root with the usual [local prerequisites](../../../README.md#exercise-the-first-slice), build the solution and web assets before starting the browser checks. Each browser run creates a disposable workspace, identity service, registry and runner.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run build
dotnet test --project tests/Packboat.Tests
npm --prefix src/Web run test:e2e -- Sqlite --application-definitions
npm --prefix src/Web run test:e2e -- SqlServer --application-definitions
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
```

The [signed-in test](../../../tests/application-composer.mjs) uses a generated relay image from a loopback registry. It saves v1 and v2, checks stale and cross-workspace access, deploys v1, reads a value across the service connection, saves v3 and checks that both container IDs remain unchanged. After removal the original version remains available. A separate graph verifies that the request excludes the administrator password, physical server name and volume name while retaining the database requirement and mount path. The [binding tests](../../../tests/Packboat.Tests/Applications/ApplicationDefinitionTests.cs) exercise shared and dedicated choices against one immutable definition.

## Observed locally on 21 December 2026

The solution build and OCI contract checks passed. Both database providers passed the populated upgrade check and reported no pending model changes. The signed-in version journey passed on SQLite and SQL Server, including keyboard navigation, the narrow layout, cross-workspace isolation and a real Docker peer read from the reviewed v1 deployment. The screenshots above are from the SQLite run. The separate SQLite composer regression also passed, covering expansion from one to three running services, both peer reads, outage, recovery and removal.

These runs used disposable local instances. The original preview and its deployments were left in place.

## Current limits

- The [Kubernetes pilot](kubernetes.md) can also deploy stateless versions. Registry reachability and platform compatibility must be established separately on each target. A loopback registry address has no implied meaning inside another cluster.
- Existing running services selected through **Use existing** are deployment-specific. This first versioning flow starts from image declarations. It cannot infer a reusable definition from a historical deployment receipt.
- The initial resource adapter supports one managed database per consumer. The new browser test checks database authoring and assignment, while [the previous MongoDB pilot](../workspace-resources/README.md) covers scoped runtime access and recovery.
- Score and ACS imports into the version editor remain future adapter work. The existing [Score experiment](../../../samples/score/README.md) and application requirements import are separate. No new public file format is required to save a version.
