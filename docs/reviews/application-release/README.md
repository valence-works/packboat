# Publish one application release

A project publisher has a verified preset build on **Build plan** and wants to hand off every image together. Keep the action beside the build so the selected capabilities and evidence remain visible. A separate publishing wizard would repeat those choices.

    Verified build → Review release → destination and image digests → Publish release
                       Cancel ↩                                    ↓
                                           Release reference and pinned images

Show a read-only receipt after publication. Keep the last release accessible across builds. Builders without publish rights can inspect results. Hide the action for unfinished builds. While publishing, disable repeated clicks. A changed review or unavailable local destination should explain how to retry and preserve the build. Cancel never writes to the registry.

Use the configured development registry and a project-scoped repository. Publish the release descriptor last. Verify every reference by digest. A failed transfer can leave reusable blobs or images but cannot expose a partial application release. Confirm by inspecting the registry independently, retrying, reloading, and checking scope, keyboard navigation and a narrow viewport. Deployment and stable promotion are separate actions.

## Try it locally

Use the [installed preset and development stack](../preset-authoring/README.md). Open **Workbench → hello-host → Build plan**. A builder with publish permission can choose **Review release** after a successful build, expand the image references and evidence, then select **Publish release**. Copy the reference from the receipt. Reload to review it again. A new build keeps the previous receipt under **Earlier application releases**.

The development portal resolves the project's existing registry destination and accepts only the configured loopback registry. It uses a dedicated `/applications` subrepository. The browser supplies the reviewed reference and project revision. The server recomputes the reference from the scoped build and rejects changed inputs. No application names, target count or target roles are built into the publisher.

The release is one OCI manifest. Its config uses `application/vnd.packboat.application.release.v1+json` and contains the build ID, preset revision, capability selection, named image references and evidence hashes. The layers carry the Keelchart plan, lock, Rivetline receipt and, when produced in the build output, the application requirements file. Only use trusted build inputs suitable for the local registry. This pilot uses no deployment credentials or physical bindings.

Packboat checks the archive hashes, uploads the original image blobs and reads each image manifest back by digest. Content-derived image tags retain the child manifests. The final release tag uses the build ID for discovery and recovery. The canonical reference uses the hash of the manifest bytes. Tags remain mutable in the development registry. The local project receipt records publication even if the registry is later cleared. This pilot has a single portal writer and provides no remote retention guarantee.

## Local verification

The [receipt](release.json) records the existing Contoso Core + Scheduling build published through the browser on 2026-12-20. Both linux/arm64 manifests matched the build, with 14 and 13 layer references. A separate streamed SHA-256 readback verified all 21 distinct config and layer blobs. The three evidence files matched their original bytes. This build has no application requirements file. No deployment or stable promotion ran.

- `dotnet run --project tests/OciRegistryChecks` simulates failure on a second target, retry, repeated publication and a changed archive.
- `node tests/application-release.mjs` checks the latest completed Contoso preset build. Add `--publish` to confirm local publication and replay the request. The browser check covers keyboard review, cancellation, stale approvals, request verification, organization scope, receipt reload and registry readback. The layout was checked at 375 pixels and desktop width.
- `node tests/preset-authoring.mjs` exercises the existing authoring path without rebuilding the published images.
