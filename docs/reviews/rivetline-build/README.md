# Packboat builds with Rivetline

Local Linux ARM64 qualification, 20 December 2026, on Packboat base `8fda7e7`. The [provider decision](../../product/decisions/0008-image-build-providers.md) covers ownership. The UI and the deployment contract are unchanged.

## Try it

Follow [Run locally](../../../README.md#run-locally) with an OCI-capable Docker Buildx builder. In Workbench, open **Build a new version**, select the Hello package, review the plan and choose **Build image**. Open **View operation logs** to see Rivetline assemble the image and Packboat verify startup offline. **Publish candidate** remains a separate action. A registry image can proceed directly to deployment review.

## Observations

- An isolated runner planned `Acme.Hello 0.1.0` with nine pinned package archives. Six went into the [distribution lock](distribution.lock.json). The stock host supplied the remaining three. The [recipe](distribution.recipe.json) uses the source revision of the stock assembly template. The application's own inputs are the reviewed archives and settings.
- The [SDK receipt](build-receipt.json) matched the approved platform, pinned base and baked package hashes. Packboat checked the OCI tar hash, loaded the image, verified the stock host with networking disabled and saved `verified-image.tar`. A separate loopback request to `/demo/hello` returned `Built with Rivetline in Packboat`.
- A [locked CLI replay](replay-receipt.json) reproduced the image manifest `sha256:28e880d7ccb7321b2faa23d7855f04cc6795d21108d0914ddadb7a09168a8a25` and config digest. The tar checksums differed. Each tar matched its own receipt. A changed shell file failed locked replay before image assembly.
- Packboat refused changed shell settings, a mismatched root archive hash and a changed platform before writing an SDK recipe or verified archive.
- The signed-in SQLite run built and published a candidate to a disposable registry and served HTTP by digest. A second project combined Hello and a prerelease Decisions package with a private dependency. Assembly made no further reads from the workspace feed. Existing-image launch, automatic builds, stale review rejection and rollback also passed.

## Reproduce

Run `dotnet build Nuplane.Portal.slnx` and the [first-slice checks](../../../README.md#exercise-the-first-slice). The [build assertions](../../../tests/rivetline-build.mjs) compare the original approved profile with the SDK lock, receipt, OCI bytes and runner result.

For an independent replay with the Rivetline 1.0.0 CLI, run this from a completed **local build job directory** with its original `feed/`, `inventory.json`, `profile/` and an unused output path.

```sh
rivetline build --recipe distribution.recipe.json \
  --lock distribution/distribution.lock.json --locked --output replay
```

The example receipts here omit the package feed and image archives. The downloadable plan ZIP still holds the pre-build NuGet inputs. The local job retains the SDK artifacts alongside the Docker archive for publication, which costs additional disk space. Hosted artifact retention and deployment were outside this check. No Elsa 4 GA work depends on this provider.
