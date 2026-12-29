# Testing Packboat

## Unit tests

`dotnet test --project tests/Packboat.Tests` runs the xUnit tests in a few seconds. They need no Docker, browser or network. Put new .NET tests here, in the folder for the area they cover.

The Azure environment tests run the real Pulumi provider against a simulated Azure, which takes about four minutes. They are skipped unless the `pulumi` command is on `PATH`. Use the versions in [the worker image](../deploy/azure/Dockerfile). CI sets `PACKBOAT_REQUIRE_PULUMI=1`, so a missing command fails there.

One test creates an environment in a real subscription, stops the worker halfway and lets it continue. It runs only on request, costs money and leaves the environment in place. Set `PACKBOAT_AZURE_PROOF` to a JSON file outside the repository with the worker's `Cloud` settings (one connection, `PulumiBackend` and `PulumiPassphrase`) and `Environment:Name` and `Environment:Id`. Keep the file and the Pulumi state, so a second run continues with the same environment. Then run `dotnet test --project tests/Packboat.Tests --explicit only --filter-class Packboat.Tests.Hosting.AzureEnvironmentProof`.

`Packboat.Tests.Hosting.AzureApplicationProof` uses the same file and deploys three connected services to that environment. It checks them like the worker does every minute, and waits until Azure has counted some failed requests. It updates them, tries a broken version, rolls back and removes them, while a visitor keeps requesting the site. It leaves its test secret and one file share in the environment. Set `Environment:Postgres` to `true` to add a PostgreSQL server to the environment and a fourth service that uses it.

`Packboat.Tests.Hosting.AzureSnapshotProof` takes about a minute. It makes more snapshots of a share in that environment than Packboat keeps, and checks that only the oldest one goes. The share `proof-snapshots` stays for the next run.

`Packboat.Tests.Hosting.AzureDatabaseServerProof` stops the PostgreSQL server of that environment, waits until Packboat notices and starts it again. Every application in the environment loses its database meanwhile. If the test fails, check that the server runs, and start it in the Azure portal if it doesn't.

`Packboat.Tests.Hosting.AzureMailProof` switches on the e-mail for a small site, takes the site away and brings it back. It takes up to two hours, because Azure tests every 15 minutes. Set `Environment:Email` to get the e-mails. A new address first gets a code from Azure. Enter it within 30 minutes, or no other e-mail comes.

Two other tests run only on request, because they read published images from Docker Hub, quay.io, ghcr.io and mcr.microsoft.com: `dotnet test --project tests/Packboat.Tests --explicit only --filter-class Packboat.Tests.Registry.OciRegistryTests`.

## End-to-end check

Run the commands in the [README](../README.md#exercise-the-first-slice).

The harness creates its own Keycloak, registry, and (for the SQL Server case) database containers on loopback. It exercises operator provisioning, owner and developer invitation acceptance, expired and reused invitations, wrong and unverified accounts, and cross-organization access. It then kills the worker after the runner accepts the build and checks that the browser shows the recovered build executing alongside a queued plan. It follows the live verification log and pulls and runs the resulting registry digest. Use a supported x64 Linux host for SQL Server validation. To use an existing Chrome installation locally, set `PORTAL_BROWSER_EXECUTABLE`. Test logs are saved under `.artifacts/tests`.

## Environment selection after reload

After building the solution and the web app, run the focused check with
`npm --prefix src/Web run test:e2e -- Sqlite --environment-overview`.
The harness seeds an empty environment using its disposable Owner and verifies selection after reload at 1440 px and at 320 px with touch emulation using its read-only Developer.

The same browser check can be run on hosted staging from a trusted checkout with the web dependencies and Chromium installed. The setup command creates or reuses the empty **Navigation QA Reload** environment in **Packboat #64 Navigation QA**. The verification command checks the inspector, selected link, and route after reload in separate 1440 px desktop and 320 px mobile touch sessions, then confirms sign-out on both.

Point `PACKBOAT_QA_1PASSWORD_MOUNT` at the local `.env` mount for the **Packboat Staging** 1Password Developer Environment. For a release check, set `PACKBOAT_QA_EXPECTED_JS` and `PACKBOAT_QA_EXPECTED_CSS` to the two `/assets/index-…` paths from the staging deployment receipt. Supplying both paths makes the commands fail if staging serves a different bundle.

```sh
export PACKBOAT_QA_1PASSWORD_MOUNT=/absolute/path/to/packboat-staging/.env
node tests/staging-environment-reload.mjs seed
node tests/staging-environment-reload.mjs verify
```

Setup uses the dedicated Owner's `PACKBOAT_QA_FIXTURE_OWNER_USERNAME` and `PACKBOAT_QA_FIXTURE_OWNER_PASSWORD`. That account belongs only to the QA organization. Verification uses `packboat-staging-validation` and `STAGING_VALIDATION_PASSWORD` from the mount. The verifier requires Developer membership with build and publish disabled, confirms the account cannot manage environments, and blocks application writes.

A protected runner can instead inject the matching Owner variables for `seed` and `PACKBOAT_QA_READER_USERNAME` and `PACKBOAT_QA_READER_PASSWORD` for `verify` without using the local mount. Both commands print sanitized JSON with the served asset paths and exit unsuccessfully if a required checkpoint fails.

## Applications journeys

The [Applications workflow](../.github/workflows/applications.yml) runs the composer, image catalog, Orders template, saved versions, named environments, design without a runner, Azure environments, shared connections, database grants and web hosting journeys on SQLite for every pull request. Run one locally with its flags from that file, for example `npm --prefix src/Web run test:e2e -- Sqlite --orders-template`. Web hosting also needs Caddy 2.11.9 on `PATH` or in `PACKBOAT_CADDY`.

On Linux the harness starts Chromium through [browser-without-netlink.py](../tests/browser-without-netlink.py), which needs Python 3. Chromium fails waiting requests with `ERR_NETWORK_CHANGED` whenever Docker adds a container or network, so the script hides those changes from it. Launch browsers in new journeys with `launchBrowser` from [browser.mjs](../tests/browser.mjs).

## Packboat on one server

The [One server workflow](../.github/workflows/one-server.yml) builds the images and the `packboat` command, installs Packboat with them and uses it as its first owner: signing in with an authenticator app, building an image, adding a person, moving to another name. It runs the hourly backup once through systemd. It updates to releases that don't start, which has to be undone, stops an update halfway, and updates to a good release. Then it deletes the installation and restores it from its backup. A container plays the server with the backups, once as S3 storage and once over SFTP. Azure Blob Storage is not in it. The [Release workflow](../.github/workflows/release.yml) runs the same check on exactly what it publishes.

`tests/one-server.mjs` uses ports 80 and 443 and `/opt/packboat`, so run it on a machine that you can throw away. It needs `setfacl`, and removes the default ACL of `/opt`. First run `deploy/one-server/build.sh 0.0.1-dev <folder>`, then set `PACKBOAT_COMMAND` to `<folder>/packboat`. `tests/one-server-headless.mjs` needs the same. It removes that Packboat, and installs one with only the API and one with a provider of your own.

Some GitHub runners have a program of GitHub itself on port 443, and the installer refuses to share that port. The workflows therefore start the check with [own-network.sh](../tests/own-network.sh), which gives Packboat and Docker a network of their own on the same machine. The installer and its check of the ports are the released ones. That script needs systemd and restarts Docker. You don't need it on a server where both ports are free.

## Releasing

Start the Release workflow on `main` with a new version, such as `0.1.0`. It publishes the three images on GitHub's registry and a GitHub release with the command. The command installs images of its own version.

## Opt-in journeys

CI does not run the Kubernetes and Linux server journeys, such as `--local-kubernetes`. The review for each feature under [reviews](reviews) gives its exact command.
