# Build an application from a preset

A local Packboat project builder wants a scheduled workflow host without selecting native packages. Open the project's Build plan, choose the installed Elsa Core preset, optionally select Run on a schedule, review what changes and explicitly build the two images. Keep the existing package plan reachable. A successful build has a receipt and downloadable Server and Studio archives. Publication, launch and application readiness remain separate.

Use an inline panel on Build plan so the project and existing package actions stay visible. A separate catalog would introduce another route for a single preset. Keep target details collapsed, identify unchanged targets and show a new review after selection changes. A disabled installation leaves ordinary authoring unchanged. Reject unknown selections, stale reviews and attempts across organizations. Preserve the last submitted selection and build result across reloads. Test a narrow viewport and keyboard controls alongside both real builds.

## Try it locally

1. Sign in as a project builder and open **Workbench → hello-host → Build plan**.
2. Select **Use Elsa Core** or **Configure preset**. Leave **Run on a schedule** clear for the control or select it to include recurring starts and the Timer activity.
3. Choose **Review preset**. Expand **Packages, features and sources** to inspect the native changes. Changing the selection clears this approval.
4. Choose **Build images** in the preset panel. This queues a separate local job. Reopen Build plan to find the latest submitted selection, Keelchart plan, lock, receipt and both OCI archives. The package plan, its Live work list and its single-image publication path remain separate.

[Desktop review](review.png) · [375 px review](narrow.png)

## Install the pilot

Use an operator-controlled checkout of application-capability-spec (tested at `50a83ea`) and its qualified ARM64 replay bundles. See [the original proof](https://github.com/valence-works/application-capability-spec/blob/50a83ea/conformance/core-scheduling/END-TO-END.md) for staging stock and scheduled inputs. The bundle directory must contain `stock/` and `scheduled/`, each with the prepared contexts, archives, base layouts, plan, recipe and distribution lock. No prebuilt application images are used. Select an OCI-capable Buildx builder. From Packboat's root, follow the normal local setup and set the runner profile before launch.

```sh
python3 tools/PresetPilot/install.py "$ACS" "$BUNDLES" "$PWD/.artifacts/core-preset"
export Runner__PresetRoot="$PWD/.artifacts/core-preset"
dotnet run --project src/AppHost
```

The installer builds the CLI and checks the plan, recipe and lock hashes against ACS evidence. Keep this folder outside of the runner's job store. The runner invokes Keelchart with the authored capability IDs, compares the complete result with the qualified projection and checks the review again before execution. Rivetline performs locked replay with the local archives and base layouts. The runner compares each target to the reviewed inventory and checks both OCI checksums before enabling downloads. An operator must qualify a new combination before installing it. No Elsa feature mapping lives in Packboat.

Use `node tests/preset-authoring.mjs` with the local seed accounts to test review and rejection. Add `--build` to queue both builds in Contoso, reload during execution and verify the downloads. This needs the local stack on port 5315 and Playwright Chromium or `PORTAL_BROWSER_EXECUTABLE`.

## Local evidence

The [build summary](builds.json) records the two reviewed selections and digest checks. The browser test covered project access, CSRF, unknown selections, stale reviews, cross-project reuse, keyboard edits, narrow layout, reload, scoped files and ranged downloads. The final rerun reproduced the manifests used for the runtime checks.

| Target | Core | Core with Scheduling |
| --- | --- | --- |
| Server | 157 packages, 45 resolved features | 158 packages, 53 resolved features |
| Elsa Studio | 2 packages, 8 resolved features | Same manifest and inventory |

The [stock Server](replay-stock.json) completed a workflow and exposed no Timer. The [scheduled Server](replay-scheduled.json) activated the locked package, ran a recurring start, fired a Timer manually and completed two published Timer runs. The ACS runtime probe ran each exact image offline with disposable settings. Both remained ready at generation one and completed a subsequent workflow. Both logged the known restart requirement when Nuplane attempted shell replacement and a discovery warning for the EF Core analyzer. This test makes no hot-reload claim.

These are local Linux ARM64 checks. No Studio runtime test, paired publication, paired deployment, hosted worker or GA change is included.
