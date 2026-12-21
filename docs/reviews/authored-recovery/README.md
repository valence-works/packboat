# Change a deployed release's database

A project operator has already deployed a Packboat build in two environments. A newer build may exist. Find the deployed build under its preset, open Staging and choose a prepared PostgreSQL database. Keep release identity, current binding and the unaffected environment visible at review. Show the consumers moving together, downtime, data isolation and recovery before explicit confirmation. Keep this in the deployment panel so returning to the earlier build needs no new workflow.

Cancel discards approval. During checks prevent duplicate submits. Missing access, missing resources and stale reviews must leave the running binding alone. On failed readiness try to restore service and offer retry if recovery is interrupted. After success offer a reviewed switch back to the retained database.

Demonstrate the change and restore in a signed-in browser, check keyboard and narrow layouts, verify both databases retain separate records and confirm Development and the published build remain untouched.

## Try it locally

1. In Contoso, open **hello-host → Build plan → Application preset → Elsa Essentials**. Expand **Earlier application releases** and find build `f5d2ed1a`. The latest build is available for a fresh setup.
2. In **Staging**, choose **Review restore to staging_f5d2ed1a_alternate**. Both databases already have data. Check the build, connection, consumers and unaffected environment. Cancel or confirm **Restore database**.
3. Wait for **Ready**, then review the return to `staging_f5d2ed1a`. The same image and port serve each database. This switches the running application between independent histories. It does not migrate or undo data. Keep the local PostgreSQL container running because its storage is disposable.

On a [freshly deployed release](../self-service-environments/README.md), use **Change database → select the empty alternate → Review change → Apply change** first. After that, Packboat retains one previous deployment per environment. If startup fails, check the recovery message and readiness before trying again. An unfinished change blocks further changes until recovery succeeds.

[First change](review-change.png) · [Restore review](review-restore.png) · [Failed startup and automatic recovery](recovery.png) · [Restored release](ready-mobile.png) · [Runtime evidence](observation.json)

## Local verification

The shared deployment runner already handled pinned Packboat releases. This pass made earlier releases separately addressable, kept the build and unaffected environments visible at confirmation and exercised the authored path by exact build ID. No application-specific rules were added to the product.

In the signed-in browser, review and cancellation preserved the running instance. Incorrect release references, stale approvals, cross-environment submissions and approval replay were rejected. Review received keyboard focus and the layout fit at 375 pixels. After switching, the alternate completed Write Line and Purchase Approval with zero incidents and returned Automatic for 500. During a reviewed restore we stopped only the starting Staging application before readiness. Packboat automatically restarted the alternate on port 53060 and its new approval was readable. A fresh review then restored the original container and its earlier approval. The manual retry path after an interrupted recovery was not exercised.

The [baseline](../self-service-environments/observation.json) and alternate records were checked through the application and against PostgreSQL. All three stores kept their own executions, outputs and decision versions. Development and six unrelated running application containers retained their IDs and start times. Eight files including the lock, requirements, build receipt, OCI archive and release receipt remained byte-identical. An imported release also passed the signed-in status check.

### Reproduce with a fresh pilot

Set `PACKBOAT_PRESET_BUILD` to the full published build ID, `ACS` to the specification checkout and `ORG` and `PROJECT` to the Contoso IDs. Use a fresh two-environment fixture. The baseline writes test records and restarts each application once **before** the switch test. The next steps leave Development running.

```sh
verify() {
  python3 tools/RequirementsPilot/verify-environments.py "$ACS" .artifacts/dev "$ORG" "$PROJECT" "$PACKBOAT_PRESET_BUILD" "$@"
}
verify > baseline.json
PACKBOAT_CHANGE_DATABASE="staging_${PACKBOAT_PRESET_BUILD%%-*}_alternate" node tests/release-bindings.mjs --staging --apply-change
verify --change baseline.json > change.json
node tests/release-bindings.mjs --staging --restore
verify --restore baseline.json change.json
```

For the optional failure check, before the final restore use `--staging --restore --expect-recovery` and interrupt only the retained Staging application's startup on the disposable fixture. After recovery run `verify --recovered baseline.json change.json` and proceed with the normal restore.
