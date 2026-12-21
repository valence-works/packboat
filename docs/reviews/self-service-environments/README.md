# Set up a release environment

A project builder has published an application with a shared PostgreSQL requirement. They want to try it in Development and Staging without a per-build setup script.

    Published application release
      Development → Set up PostgreSQL → Review → Create database or cancel
                  → Select approved database → Review deployment → Deploy release
      Staging     → Same actions, separate connection and status

Keep both environments visible. Reuse prepared grants where available. Explain local storage lifetime and consumer impact before creating anything. Keep credentials on the runner. Setup should survive a reload, refuse stale confirmations, show a retry after failure and never replace an existing environment. Deployment remains a separate confirmation. A missing trusted profile must leave existing deployments usable.

Check signed-in setup, keyboard and phone layout, cancellation, stale reviews, duplicate creation, access boundaries, database isolation and application readback across restarts.

## Try it locally

1. Open **Workbench → hello-host → Build plan**. Choose **Elsa Essentials** and the published build with **Route purchase approvals**.
2. Under **Development**, choose **Review setup**. Check the shared connection and consumers. Cancel makes no changes. **Create PostgreSQL** prepares an isolated server, credentials, the selected database and an empty alternate for testing changes.
3. Keep the preselected database or choose another approved empty database. Choose **Review deployment → Deploy release**. Repeat in **Staging**. Prepared environments and deployed releases retain their existing controls.
4. Use **Refresh status** to check each server. Removing an application leaves its database in place. Stopping the disposable PostgreSQL container erases its data. A populated store cannot be reused as an empty deployment target.

[Setup review](setup-Development.png) · [Running environments](ready.png) · [Phone layout](ready-mobile.png) · [Runtime evidence](observation.json)

## Operator setup

Use the [local authoring installation](../unified-presets/README.md). Install trusted deployment profiles once on the runner. A profile describes the approved preset revision, image, target, settings and formats of generated secrets. The filename is the SHA-256 of the approved application requirements. The browser and registry cannot supply profiles. For the qualified Linux ARM64 application, use the reviewed fixture and cache the pinned PostgreSQL image.

```sh
mkdir -p "$Runner__PresetRoot/deployment-profiles"
cp tools/RequirementsPilot/deployment-profiles/*.json "$Runner__PresetRoot/deployment-profiles/"
docker pull postgres@sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73
```

By default Docker allocates an internal bridge per placement. If its pools are exhausted, the operator can supply a JSON array of dedicated, available CIDRs in `$Runner__PresetRoot/postgres-subnets.json`. The runner tries these only when normal allocation fails. Reserve a separate range for each environment. PostgreSQL has no published host port. Keep the runner and its artifacts private. This local pilot does not manage durable database storage or database teardown.

## Qualification

Using a fresh published preset build, set `PACKBOAT_PRESET_BUILD` to its full build ID and run the signed-in browser checks. Omit both flags for a read-only check of an existing Development deployment.

```sh
node tests/release-bindings.mjs --setup --deploy
node tests/release-bindings.mjs --staging --setup --deploy
```

Build `f5d2ed1a` used no per-release installation script. The first attempt encountered exhausted Docker pools and left no placement. Retry after pool configuration succeeded. The checks covered cancellation, keyboard and phone layout, reload, duplicate setup, invalid or cross-environment approval, organization access and deployment confirmation. The original build files and release receipt stayed byte-identical. All six pre-existing application containers retained their original IDs and start times.

The [two-environment witness](../../../tools/RequirementsPilot/verify-environments.py) ran Write Line and Purchase Approval in both placements. Both returned Automatic for 500 with zero incidents. Each database held its own execution, output and decision records. Readback succeeded across independent application restarts.
