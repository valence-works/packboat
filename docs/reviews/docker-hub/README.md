# Public Docker Hub and MongoDB on local Docker

Local pilot on Packboat base `370eeb0` with the cel-shaded UI. The [journey](../../product/registry-containers.md) follows the existing registry deployment path. An owner starts from [Container registries](registry.png) or Deployments. The example fills the [generic form](mongo-desktop.png) and leaves the password empty. [Narrow layout](mongo-narrow.png) shows the same inputs at 320 CSS pixels.

## Reproduce

With local Docker, Node, Chromium and the .NET SDK, follow the [build and browser setup](../../../README.md#exercise-the-first-slice), then run these checks. The browser test needs public Docker Hub access and an available pull quota.

```sh
dotnet run --project tests/OciRegistryChecks
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
```

The [signed-in test](../../../tests/docker-hub.mjs) uses a disposable organization, a unique volume and a random test password. Its first deployment uses the shorthand `mongo`. The replacement uses `library/mongo`. Both request tag `8.0`. A future tag can resolve to a different digest. Review it before confirming.

## Observations

- Local Linux ARM64 resolved the same platform manifest on both reviews, `sha256:6661e5c4a860b1a0dbb9101f7b84a382b0d3d5698e04d74c478890050f53ea7d`. The first review reported new storage. The [replacement review](mongo-reuse.png) reported the original volume identity as retained.
- Editing preserved the form. An invalid mount and a changed mount after review were rejected. Review and history omitted the test secret. The host address in the [running receipt](mongo-running.png) matched the Docker loopback mapping. The generic runner reports process state and any Docker health signal. MongoDB readiness was verified separately.
- An authenticated MongoDB shell wrote a document, then read the same value after removal and replacement with a different container ID. A separate local run also wrote and read a second document with the MongoDB Node driver via the two published loopback ports. Exact ports vary.
- The existing local HTTP image check passed, including digest confirmation, opening the app, logs, restart, removal, history and cross-organization denial. The registry checks covered operator restrictions, malformed settings, storage paths and the existing template contracts.

## Boundaries

The original pilot used one standalone slot. [Named services](../../../samples/harbor-notes/README.md) now let several containers run together. The pilot offers one optional loopback endpoint and one named volume. Removing the container retains the named volume. Keep the original credentials when reconnecting. The MongoDB image only initializes users on a fresh database.

Variable values travel in the protected, expiring review ticket and the local runner request. The runner uses a temporary environment file. Docker administrators and the workload can read the resulting environment. Packboat suppresses container output for launches with secrets and journals variable names only. Use trusted images and disposable credentials. Private Docker Hub sign-in, hosted deployments and automatic orchestration are outside this pilot.

The browser run used the isolated pilot snapshot. After the parallel application release work landed locally at `fb5c54c`, the combined .NET build, web build and OCI registry checks also passed. The .NET build still reported the existing NU1903 advisory for Microsoft.Bcl.Cryptography 10.0.2 and Aspire CLI bundle warning. Hosted targets and SQL Server were outside this pilot.
