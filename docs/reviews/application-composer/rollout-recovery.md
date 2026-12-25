# Recover a local rollout

A current workspace owner can recover a stopped configuration change, including one approved by a different owner. Use **Applications → Shared settings**, **Shared secrets** or the affected resource’s **Shared connection**. Choose the environment that was changing.

1. Open **Rollout history** to see who approved the change and which steps completed. Packboat pauses after a partial rollout. The previous containers are kept until all replacements pass readiness.
2. Choose **Review recovery**. Check the revision and readiness on each affected service. Expand **Containers and image** to compare identities. A running process can still fail its HTTP check.
3. Before commit, **Recover services** restores the eligible previous containers. After commit, finish retiring the previous containers. **Cancel recovery** leaves everything as inspected. If approval expires or the state changes, review again.
4. A credential reported revoked cannot be restarted. Finish cleanup and review a valid replacement. Refresh the deployment address after recovery because Docker may assign a different loopback port. Check the application before retrying the original change with a fresh review.

![The second service is running but fails readiness](recovery-partial.png)

[Narrow review](recovery-mobile.png) · [Change of owner](recovery-owner.png) · [Decision and safety rules](../../product/decisions/0015-rollout-recovery.md)

## Local verification

Product revision `4cef8347d1be4e2ab3bca5858068c9bf0d03f554` and test correction `73b1505f272aaded79df19119edf630b994b2a02`. Tests ran on macOS 27.0.1 arm64 using Docker 29.8.2 with Linux arm64 containers. The two portal stores were SQLite and SQL Server. All project names, grants and data belong to disposable local workspaces.

The [SQLite](recovery-sqlite.json) and [SQL Server](recovery-sqlserver.json) histories show the second replacement failing after the first passed, interruption during replacement, and an owner losing approval between services. A second owner reviewed the live state and recovered. The checks include stale approval refusal, cancellation, keyboard operation and a 390-pixel review. Unrelated services, pinned images and overrides are checked independently. The [automated scenario](../../../tests/shared-settings.mjs) records the service identities.

## Three applications, one shared database server

On both [SQLite](combined-sqlite.json) and [SQL Server](combined-sqlserver.json), Harbor Notes wrote a note that Reporting could read. Reporting could not write. Customer Portal saw only its own data. A disposable extension of the Harbor Notes sample checked the old and new credentials over HTTP. After rotation the new credential worked on the two authorized services. Both credentials failed on the unrelated service.

A shared label change deliberately failed the second service’s readiness check after the first was ready. The owner reviewed and restored the previous containers, confirmed access with the rotated credential and retried with a valid label. The same two followers then switched to another verified DNS name for the same server. The test read the original data, wrote through Harbor Notes, restarted the runner and read the new note from Reporting. Removing Reporting’s grant invalidated a pending review before any replacement. Customer Portal kept its original container, address, data and image throughout.

The [single-image check](../../../tests/application-composer.mjs) also extended one service to three, exercised both peer reads and recovered from an outage. The saved version checks included fresh sessions, isolated environments, mobile and keyboard operation, protected input delivery and forward recovery after issuer revocation.

## Repeat locally

Use built server and web artifacts with the local test images available. Run each command separately for both portal stores. The test harness packs a shared fixture at startup.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --application-definitions --docker-environments --shared-settings --protected-secrets
npm --prefix src/Web run test:e2e -- Sqlite --shared-connections --combined-rollout
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
```

The first concurrent startup hit a file lock packing HelloFeature. Staggering the starts resolved it. An early combined test assumed loopback ports stayed fixed. The corrected test checks the original container IDs, data, access, digest and allocation, reconnects to the reported ports, and checks that the unrelated deployment retained its port too.

These are targeted local checks. The full first-slice suite, independent review, live targets and release operations remain outside this run.
