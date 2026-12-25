# Phase 5.6 · Local connection changes

In **Deployments**, choose **Purchase approvals · Development connections** and then **Review change**. The signed-in owner sees the current and proposed Decisions databases alongside the unchanged Workflows database. **Cancel** returns to the current assignments. **Apply and restart** briefly stops the whole application. If startup fails, Packboat attempts to restore the previous container and verifies readiness. After recovery, check the destination and request another review.

[Desktop review](connections-review.png) · [320 px review](connections-mobile.png) · [Recovery](connections-recovered.png) · [Applied change](connections-applied.png) · [Runtime receipt](connections.json)

## Reproduce the signed-in test

Use the [Phase 5.5 prerequisites](../../../tools/RequirementsPilot/README.md) and the [Packboat test prerequisites](../../../README.md#exercise-the-first-slice). Set `ACS` to an absolute path to the application-capability-spec checkout at `50a83ea`. From the Packboat root run the following commands.

```sh
dotnet build Nuplane.Portal.slnx
dotnet build tools/RequirementsPilot -c Release
npm --prefix src/Web ci
npm --prefix src/Web run build
(cd src/Web && npx playwright install chromium)
ACS="$ACS" npm --prefix src/Web run test:e2e -- Sqlite --connection-change
```

The [Playwright test](../../../tests/connection-change.mjs) starts a disposable development portal through the existing harness and signs in with Keycloak. The portal uses SQLite. The application uses PostgreSQL. [The operator fixture](../../../tools/RequirementsPilot/ui_fixture.py) provisions a local ARM64 deployment and stages a change to an unavailable database. The test invalidates an earlier review, exercises recovery and verifies the old deployment before the fixture copies the Decisions database with writers idle. The owner reviews again and the same image starts against the prepared database. The test reads the earlier results, runs both scenarios again, checks PostgreSQL, and removes the disposable resources. The harness writes screenshots and a receipt under `.artifacts/tests` and shuts down.

The signed-in run also checked cancellation, a read-only developer, cross-organization denial, request verification, unchanged container start time after stale approval, recovery after reload and the final state after reload. Both Write Line and Purchase Approval completed before and after the change with zero incidents. The purchase decision returned Automatic for 500 both times.

## Operating boundary

The feature is off by default. The fixture enables `Berth__RequirementsPilot=true` on the development portal. It sets `Runner__RequirementsPilot__Assembly` to the absolute path of the trusted published or built pilot DLL and `Runner__RequirementsPilot__Directory` to a private operator directory. In that directory the runner reads `<organization GUID N>/<placement GUID N>/` with `placement.json`, `split-requirements.json`, the latest successful `current.json` receipt, the proposed `authority.json` and its private `access` files. Use the same runner token for bootstrap and reconfiguration. A placement must be an unlinked, direct local placement in that organization. Keep the pilot isolated from other deployment writers.

The [portal](../../../src/Portal/OciRuntimeEndpoints.cs) limits approval to owners. Review tickets expire after 15 minutes and bind the owner, organization and placement. The [runner](../../../src/Runner/ConnectionChanges.cs) rechecks the proposal against the live container and compares the reviewed impact before invoking the Phase 5.5 apply path. The browser receives consumer names, database names, image identity, status and a protected review ticket. Access material stays local. Closing a tab does not cancel an admitted replacement.

A failed readiness check triggers automatic recovery. If the result is uncertain, check status and inspect the local container, receipt and runner state. An unresolved `applying` marker blocks new attempts until the operator reconciles the actual deployment. A successful change has no one-click data rollback. Reversing it requires a separately prepared destination and a fresh review. The pilot supports one staged database switch at a time. It does not manage migrations, undo writes, provide crash recovery or affect hosted deployments or Elsa 4 GA.
