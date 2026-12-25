# Deploy a published application locally

A builder has a release reference in Build plan and wants to run that exact application on the local Docker engine. Keep deployment beside the current and earlier release receipts. A separate wizard would hide the identity already reviewed. No package selection, build, tag lookup or publication is needed.

    Published release → Review deployment → Local Docker and named images
                                            Deploy release or Cancel
                      ← Open endpoints and check readiness for each target

Show the environment, temporary storage, automatic loopback ports and trusted profile before confirmation. An incomplete profile, unsupported requirements, mismatched digest or unavailable registry blocks launch. Leave the receipt intact. Check the reviewed inputs again before launch. Disable duplicate actions while pending. Reopen the page to observe the owned containers directly. If startup fails, clean up only containers from this attempt. Explicit removal must warn about temporary data and preserve the release and other workloads.

Acceptance includes a signed-in deployment, digest and readiness checks for both targets, cancellation, stale input and scope rejection, reload, repeat requests, keyboard and narrow screen checks, and proof the build outputs did not change.

## Try it locally

1. Follow [preset installation](../preset-authoring/README.md) and [local publication](../application-release/README.md). Run `python3 tools/PresetPilot/configure-local.py "$PWD/.artifacts/core-preset"` once on the runner host. This writes private development settings and a separate local administrator password file. Keep both out of version control, bundles and registry artifacts.
2. Open **Workbench → hello-host → Build plan**. Under **Application release published**, select **Review deployment**. Review the Local Docker platform and the image references, then **Deploy release**.
3. Wait for each target to show **Ready**. Open Elsa Studio. Use `admin` and the value in `.artifacts/core-preset/local-admin-password.txt`. The Server link opens its readiness response.
4. **Refresh status** checks Docker and the HTTP endpoints. **Remove deployment** asks for confirmation, deletes these temporary containers and their anonymous volumes, and preserves the release. A fresh deployment uses new ports and empty application data.

## Boundary

The project receipt provides the release reference. Review and confirmation read the OCI manifest, config and every target manifest by digest from the approved local registry. The config must match the receipt. Neither operation reads a recipe, build archive or Keelchart plan. The runner binds the approval to the organization, project, project revision, build, release, images, platform and installed settings. Deployment pulls the exact references before creating any containers. Scoped Docker labels distinguish releases from ordinary project workloads. Status uses Docker observations and HTTP responses. The deployment is disposable, with a single local runner and one instance per release. This is separate from stable promotion, hosted deployment and Elsa GA.

The trusted profile declares the preset revision, ordered targets, HTTP ports, readiness paths and environment values. Browser URLs can refer to any named target, while internal URLs refer to earlier targets on the Docker bridge. The Packboat runtime has no Elsa target names or feature settings. The Core pilot provisions temporary development credentials at profile installation. Containers in this local pilot share that profile's settings. Only use trusted releases on a private development machine. External requirements need a separate binding review and are rejected here.

## Local verification on 2026-12-20

- On Linux ARM64 the Contoso release from Phase 6.1 passed deployment through the signed-in browser. The [four workflow executions](scheduling.json) used the ACS Core scheduling runtime probe against the deployed Server. The recurring start, manual Timer and two published Timer runs completed with no incidents. The existing Nuplane reconciliation warning about restart-required shell replacement recurred. The original generation stayed ready.
- Removed the probe pair through the UI and deployed the same release again. Both [Docker manifest descriptors](observation.json) matched the release pins. Build directory listing, timestamps, file sizes and inode numbers for the journal, plan, lock, receipt and archives stayed unchanged. The clean deployment opened Studio, signed in and loaded Workflow definitions. Backend profiles and Home layout returned 403 and 404 respectively during Studio startup. Neither blocked this journey.
- Run `node tests/application-deployment.mjs` for the latest published Contoso build. Add `--deploy` to launch it if absent. The checks cover organization isolation, request verification, stale approvals, keyboard confirmation, cancel, repeated requests, reload, narrow layout and readiness. The explicit test pair removal was a separate signed-in action. The existing application-release and OCI checks remain independent.
