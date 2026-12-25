# Orchard Core CMS on the organization Berth

Packboat’s Marketplace template runs Orchard Core CMS 3.0.1 on the existing local Docker Berth. Review authorizes one immutable image, the Blog recipe, SQLite and a named volume belonging to the organization. Confirmation uses the same durable launch, recovery, logs, stop, restart and removal operations as other OCI workloads. No Workshop project or image build is required.

| Reviewed input | Value |
| --- | --- |
| Publisher and tag | `docker.io/orchardproject/orchardcore-cms-linux:3.0.1` |
| Upstream index | `sha256:2085462dbeb1f77dc7e4425f3ed711c1328395ee1cde1ef32fc71ce7ed2931cf` |
| Linux AMD64 manifest | `sha256:e07ef83b08db727bcfb024b9ed5a1f3650c0146835498a29206fa5a0c89756d2` |
| Source verification | Unknown. Review checks the release pins, manifest bytes and image configuration. The template supplies no publisher-signature assertion. |
| Placement | Native Linux AMD64 Docker engine. The reviewed index contains one runnable platform. |
| Endpoint | Random loopback host port mapped to container port 80. The setup page and site open at `/`. |
| Storage | `packboat-<organization UUID without hyphens>-orchard-data`, mounted read-write at `/app/App_Data` using Docker's local driver. |
| Database | `/app/App_Data/Sites/Default/OrchardCore.db` |
| Fixed configuration | `HOME=/app/App_Data`, `OrchardCore__Default__DatabaseProvider=Sqlite`, `OrchardCore__Default__RecipeName=Blog`, `OrchardCore__Default__Features__0=OrchardCore.HealthChecks` |

The template imports the upstream release through Docker Hub. The Orchard Core repository uses the BSD 3-Clause license. The pinned image also contains upstream dependencies, including the .NET runtime. [Release](https://github.com/OrchardCMS/OrchardCore/releases/tag/v3.0.1) · [Publication workflow](https://github.com/OrchardCMS/OrchardCore/blob/v3.0.1/.github/workflows/release_ci.yml) · [Publisher Dockerfile](https://github.com/OrchardCMS/OrchardCore/blob/v3.0.1/Dockerfile-CI) · [Orchard Core license](https://github.com/OrchardCMS/OrchardCore/blob/v3.0.1/LICENSE).

The Marketplace review and retained deployment journal now include the versioned template contract fingerprint. [Template contract and compatibility](deployment-template-contract.md)

## First launch

Review shows whether confirmation will create storage or reuse a retained volume. Only an authorized organization manager can confirm. Open the loopback endpoint once the process runs and enter the site name, time zone and initial administrator credentials in Orchard's setup form. The password goes directly to Orchard. [Setup module](https://docs.orchardcore.net/en/stable/reference/modules/Setup/) · [Blog recipe](https://github.com/OrchardCMS/OrchardCore/blob/v3.0.1/src/OrchardCore.Themes/TheBlogTheme/Recipes/blog.recipe.json).

A running container may serve the setup form before the site is ready. Packboat probes the observed loopback port at `/health/live`, with a short deadline. A successful plain-text `Healthy` response proves Orchard's application check passed. A missing endpoint, unexpected response or timeout gives `Unknown`. Docker image health is independent and absent on this release. The health endpoint establishes application liveness. It does not characterize database integrity or backup recovery. [Health checks module](https://docs.orchardcore.net/en/stable/reference/modules/HealthChecks/).

## Removal and recovery

Stop keeps the current container and data. Restart operates on that same container. Removing a stopped container frees the Berth and preserves its named volume. To replace the container, return to the template, review the retained volume and confirm a new launch. A replacement opens the existing site and carries the original volume ID. The journal keeps the reviewed source, both digests, mount, database, recipe, readiness path and whether the launch reviewed new or retained storage.

The runner persists the ownership claim alongside its Berth journal and verifies the Docker volume's identity labels and driver before mounting. Missing previously provisioned data blocks another launch. A same-name foreign volume or damaged claim blocks adoption. Recovery from external deletion requires the operator's backup and matching claim. There is no volume-delete action, automatic reset, backup service or database migration in this profile. Keep backups of both the volume and the runner's artifact directory when retaining valuable data.

## Qualification

Build the runner and execute the isolated fixture from the repository root.

```sh
dotnet build src/Runner
node tests/orchard-template.mjs
```

To verify the published release metadata directly on any architecture, run `dotnet test --project tests/Packboat.Tests --explicit only --filter-class Packboat.Tests.Registry.OciRegistryTests`. This uses the production registry resolver and verifies the index, platform manifest and image configuration bytes.

On Linux AMD64 the runner fixture exercises the actual Packboat runner, stored launch input, fresh Orchard setup, readiness, SQLite file, logs, stop/restart, retained replacement, stale review rejection and loss of retained storage. The test removes only its UUID-scoped fixtures.

On Linux ARM64 the same script checks the production platform rejection, scope, volume ownership and empty occupancy. An additional upstream-only compatibility exercise can be run with `node tests/orchard-template.mjs --upstream-emulation` on a Docker engine with AMD64 emulation. This directly runs the pinned upstream binary to inspect the setup form, create the Blog, check its health and reopen the same SQLite-backed site in a new container.

Local observations on 2026-12-02 used an ARM64 Docker engine with explicit AMD64 emulation for the upstream application. Setup returned HTTP 200 while the health path returned 404. After completing setup, the path returned HTTP 200, `text/plain`, `Healthy`. A second container using the same volume served the original Blog title, kept its nonempty SQLite file and returned `Healthy`. The production runner refused to launch the AMD64 template on this ARM64 engine.

Native Linux amd64 CI completed the reviewed deployment, initialized the upstream Blog, observed the application’s Healthy response and exercised replacement with retained data. [Browser capture](reviews/handcrafted-portal/orchard-berth.jpg) · [Native qualification](https://github.com/valence-works/packboat/actions/runs/46807560453)
