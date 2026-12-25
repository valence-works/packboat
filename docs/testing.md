# Testing Packboat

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

## Opt-in journeys

`tests/slice.mjs` accepts extra flags for journeys that need more time or special infrastructure, such as `--application-composer`, `--local-kubernetes` and `--web-hosting`. CI does not run them. The review for each feature under [reviews](reviews) gives its exact command.
