# From an application release to shared PostgreSQL

A local project builder has a verified application from Studio. They want to publish it once, see which consumers share a connection and run the pinned release against a prepared database. Keep the existing preset build and its deployment intact. Use a separate imported build panel so a new preset build cannot change this release's source.

    Imported build → Review release → Publish release
    Published release → Select database → Review deployment → Deploy release
    Running deployment → Inspect consumers and readiness → Remove with confirmation

The operator installs the approved build, profile and disposable databases for this project. The browser chooses from those grants. It never submits URLs or credentials. Existing build and publish permissions apply. This grants no right to change workspace connection assignments.

Keep the selected database visible. Changing it invalidates review. Cancel returns to the selection. Missing or incompatible requirements, occupied databases and stale or foreign grants must block launch. Show the selected database on reload. Removing the application keeps PostgreSQL data and the immutable release. A new bootstrap requires an empty database.

Check signed-in publication, narrow layout, keyboard and cancellation, rejected overrides, registry readback, image digest, actual workflow and decision writes, restart readback and unchanged build evidence.

## Try it locally

1. Sign in as `contoso-dev` and open **Workbench → hello-host → Build plan**. The **Essentials + Decisions** imported build appears above the existing preset.
2. On a fresh installation use **Review release → Publish release** once. Expand **Images** and **Composition and build evidence** to see the image, requirements, lock and receipt digests.
3. Choose an approved empty database. Select **Review deployment** and check the environment, logical connection and consumers. Select **Deploy release**. The runner pulls the named target by digest and rechecks the grant before startup.
4. **Open server** opens the readiness response. This release has one server target. **Remove deployment** removes its app container and temporary files after confirmation. The database survives removal, so choose the empty alternate on a subsequent deployment. Packboat refuses to initialize a populated store.

## Operator setup

Use the local development registry and a project with an existing artifacts directory. The operator runs this once with the approved Rivetline build available, the pinned PostgreSQL image cached and the ACS checkout at `50a83ea6`. Use a free Docker subnet if automatic allocation is unavailable.

```sh
dotnet build tools/RequirementsPilot -c Release
export RIVETLINE_ORIGIN=http://127.0.0.1:15872
python3 -B tools/RequirementsPilot/release.py "$ACS" "$PWD/.artifacts/dev" \
  22222222-2222-4222-8222-222222222221 22222222-2222-4222-8222-222222222222 \
  beae5ee8-48f2-44c5-85ad-bf04663a0415
node tests/release-bindings.mjs --publish --deploy
```

The installer stages the verified archive and its evidence, a private deployment profile and disposable PostgreSQL grants. The installer and the pilot adapter own the sample title, environment settings, migration policy, connection variable and readiness path. Runtime access material stays out of the release, browser and Docker command line. Treat the local Docker engine and runner files as privileged. PostgreSQL uses temporary memory-backed storage on an internal network. Stopping that database container loses the data. The application also joins Docker's bridge for loopback HTTP. This pilot covers one target and one shared read-write PostgreSQL connection. Existing stores, data migration, arbitrary imports and hosted environments are outside this pilot.

## Observed locally

The signed-in browser published once. The initial internal-only network allowed database initialization but prevented loopback readiness. Packboat removed that attempt. After attaching the application to both networks, the browser deployed the same release twice against fresh stores. The second run used the host settings supplied by the adapter. Both used the same image digest. Removing the first successful deployment retained its database and release. A review of the populated database was refused.

The [final observation](observation.json) records the release, registry evidence and running image digests, workflow executions, decision hash and migration counts. Independent registry reads checked the release manifest, configuration, evidence layers and image manifest against their digests. The ACS witness in `conformance/essentials-postgresql/qualify.py` ran WriteLine and Purchase Approval, checked workflow versions, artifacts, executions, terminal output and decision rows in PostgreSQL, then read the result back through the API after an application restart. Input 500 returned Automatic. The unused alternate had zero public tables.

Browser checks included keyboard review, cancellation, a 375-pixel viewport, switching databases, stale confirmation, an unknown grant, missing CSRF, cross-organization denial and status after reload. The Core + Scheduling server and Studio stayed ready with their existing container IDs. No rebuild or external publication was needed.
