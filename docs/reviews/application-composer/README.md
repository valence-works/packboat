# Packboat application composer on local Docker

An operator can now run one image without designing a diagram, then add a second service without replacing the first. The same application review and receipt also support a graph of new images and existing services. See the [design](../../product/registry-containers.md) and [Score experiment](../../../samples/score/README.md).

## Try it

1. Open **Applications → Deploy an image**. Choose an authorized source, enter the image, and select **Inspect**. Packboat suggests environment names, exposed TCP ports and declared mount points from the pinned platform configuration. Image values stay private. Defaults remain in the image unless overridden. You can also enter settings manually.
2. Keep the service private or publish one loopback HTTP or TCP port. For HTTP, optionally set a readiness path. Add environment settings, mark secrets, and choose persistent storage if needed. Review and deploy. The review expires after 15 minutes. Back preserves inputs. Leaving the editor discards them.
3. Choose **Add services** on a running application or start through **Compose application**. Add images or select **Use existing** for a running service in this workspace. Select a new consumer and choose **Connect**. Pick a provider, a variable and the address format. Use the internal port. The connection editor shows the resulting value.
4. Review the startup order and **Create** or **Keep** action for each member. Deploy once. Select a node for details and controls or a connection to inspect its address. Use **Inspect deployment** for stop and restart. A failed operation retains its partial receipt for inspection. Ungroup preserves all containers. Removal stops owned containers in reverse order and retains named volumes.

![A reader consuming two services on the same workspace network](composer-running.png)

[Single image](quick-deploy.png) · [Compose](composer.png) · [Mobile](composer-mobile.png) · [Dark](composer-dark.png) · [Review](composer-review.png)

[Save and reopen a version](versions.md) to reuse a graph with fresh deployment inputs.

## Ownership and limits

The following applies to ordinary service connections. For scoped database access and lifecycle protection, see [workspace resources](../workspace-resources/README.md).

- A shared member refers to an exact running launch. Its settings and credentials stay with the owner. Adding it does not provision a database or copy secrets. An application can remove its own consumers without removing shared providers. The runner blocks removal of an owned service referenced by another application. Stopping a provider can interrupt all consumers.
- The workspace network gives all its services network access to each other. A connection supplies an address and startup order. It does not enforce network isolation or grant database permissions. Supply separate credentials per consumer. Docker operators can inspect the environment. Packboat hides secret values in reviews and receipts and suppresses logs for these services.
- Up to 32 services and 256 connections, with at most 24 environment entries per service including connections. One named mount and one loopback port per service. The graph must be acyclic at review. Existing services keep their configuration. To add connections to a running consumer, plan a separate replacement. No in-place rewiring, automatic rollback or cross-workspace sharing.
- **Running** describes containers. **Ready** requires running members and at least one configured HTTP check with all configured checks passing. Only a check that exercises a dependency verifies connectivity to it. Starting a provider does not wait for application-specific readiness. Consumers should retry transient failures.
- [Target registration](../../../src/Portal/ContainerApplicationEndpoints.cs) selects an enabled operator-provided adapter. [Local Docker](../../../src/Portal/LocalDockerTarget.cs) is the only implementation. The runner rechecks launch identity, ownership, active services and storage. Target provisioning, Kubernetes, cloud deployments and automatic Score import are outside this pilot. Project releases and Elsa GA are independent.

## Multi-target baseline

On 21 December 2026 the local merge `d21c77e` preserved both the Docker checkpoint `388976d` and the cached main revision `5284f23`. The two sides added separate entries to the product checkpoint. Both entries were retained. No running workspace was migrated.

| Local check | Result |
| --- | --- |
| [Signed-in composer](../../../tests/application-composer.mjs) on SQLite, Chromium and Docker | Passed on the merge and again with the target guard. A single image grew into three services. The original container survived, the reader reached both peers, stale approvals failed, and the application recovered from an outage before removal. |
| Target selection with a valid review | A repeated target returned 400 and an unknown target returned 404. Neither launched the service. An explicit `local-docker` query found the application deployed through the default route. |
| [Project onboarding](../../../tests/project-onboarding.mjs) | Passed on the merge through build and publication to the disposable loopback registry. An initial machine-cache override hid the test feed. Scoping that override to the sample package restored the test's own source mapping. |
| .NET and web builds, [artwork checks](../../../tests/harbor-art.mjs) and [OCI checks](https://github.com/valence-works/packboat/blob/7616841/tests/OciRegistryChecks/Program.cs) | Passed. The .NET build reported ASPIRE010. Restore used the local cache with NuGet auditing off. The earlier dependency advisory below remains unassessed. |
| [Shared MongoDB runtime](../workspace-resources/README.md#local-evidence--21-december-2026) and public Docker Hub | Earlier pilot evidence. The merge left the runner, persistence, runtime UI and these two tests unchanged. The live database and public registry suites were not repeated during consolidation. |

The [composer draft](../../../src/Web/src/runtime/application.ts) can hold transient secret values. The [deployment receipt](../../../src/Persistence/ContainerApplications.cs) identifies concrete launches. Neither is safe to reuse as a portable definition. The [Score example](../../../samples/score/README.md) already expresses a workload's database requirement. The [identity decision](../../product/decisions/0002-system-identities.md) already separates logical services from environmental placements. The subsequent [application definition decision](../../product/decisions/0009-application-definitions.md) records how the composer now saves editable intent.

## Local verification · 21 December 2026

From the repository root with local Docker, the .NET SDK, installed web dependencies and Playwright Chromium, run the following checks. Use distinct free private /28 ranges via `PACKBOAT_PILOT_SUBNET_SERVICES` for the two container suites if Docker has exhausted its default network pools.

```sh
dotnet build Nuplane.Portal.slnx
dotnet test --project tests/Packboat.Tests --no-build
npm --prefix src/Web run build
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
npm --prefix src/Web run test:e2e -- Sqlite --project-onboarding
```

The [signed-in composer check](../../../tests/application-composer.mjs) used a generated Node HTTP image with no Packboat descriptor. A first deployment kept its container ID while a second provider and a reader were added. The reader returned both provider messages through Docker DNS. Stopping the second provider degraded the application and restarting it restored readiness. Removal succeeded. The check also covered hidden settings, secret clearing on image change, cross-organization access, cycles, changed image digests, stale extension reviews and keyboard navigation.

The [Docker Hub check](../../../tests/container-applications.mjs) uses a separate, optional [Harbor Notes example](../../../samples/harbor-notes/README.md). Two copies of that sample use the same database and collection when pointed at the same instance. Its disposable administrator account is for the local example only. [The independent Score provisioner](../../../samples/score/provisioners/mongodb.provisioners.yaml) demonstrates a database-scoped application account separately.

![A second application references pair-db, with the other application linked above the diagram](application-shared.png)

The shared-service check verified that the owner could see the other application and could not remove the shared database. The API also rejected removal. Removing the consumer kept the original database container ID and the original application remained ready. This proves lifecycle protection within one workspace. Per-application data isolation and automated database account provisioning remain separate work.

The OCI checks, .NET build, web build and project onboarding check passed locally. The .NET build still reported NU1903 for Microsoft.Bcl.Cryptography 10.0.2 and ASPIRE010 about CLI bundle configuration.
