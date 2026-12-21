# Change a deployed release's shared connection

A builder wants to try a different prepared PostgreSQL database in Staging while Development stays online. Keep the current binding visible in Build plan. Review the old and new names, consumers, interruption, data boundary and recovery in the environment panel. A second deployment wizard would hide the running instance.

    Ready → Change database → Choose database → Review change → Apply change
    Ready → Restore previous database → Review → Restore database
    Startup failure → Restart original and verify readiness → Report recovery

Cancel keeps the current application. Invalidate review on a changed selection, instance, grant or profile. Confirm before each switch. Never copy or delete database contents. Keep one previous container, reuse the loopback port and check the application endpoint before committing. If automatic recovery cannot be verified, offer a retry and block conflicting actions. Keep project permissions, grant validation and registry verification.

Verify signed-in keyboard and mobile use, stale and cross-placement refusals, failure recovery, a successful change and a return to the previous binding. Compare the other environment, immutable release and stored approvals before and after.

## Try it locally

Under **hello-host → Build plan → Essentials + Decisions**, find the Staging deployment. From a [fresh two-environment installation](../release-environments/README.md), choose **Change database**, select the empty alternate and use **Review change → Apply change**. After a successful switch, **Review restore to … → Restore database** swaps back to the retained container. The two databases keep independent histories. To switch again, review the reverse operation. Removing a deployment also removes its retained container.

The runner validates the registry release, image and requirements for review and apply. The confirmation covers the project revision, placement, active and retained container IDs and start times, deployment profile, database assignments and access fingerprints. Before it stops the original server it checks the live containers and grants again. A new target must be empty. Only the exact retained container can return to a populated target.

An atomic file in the placement directory records the original container and attempt before the stop. The replacement uses the same pinned image and loopback port. A successful application readiness check commits the change. On failure the runner removes the attempted replacement or stops the retained target, restarts the original and checks readiness. If recovery cannot be confirmed, refresh and use **Retry recovery**. Other changes remain blocked until the interrupted attempt is resolved.

## Repeat the signed-in checks

With the pilot running, set the browser executable as for the other release checks. The first command only reviews and cancels. The second switches databases. The third restores the previous one.

```sh
PACKBOAT_CHANGE_DATABASE=staging_approval_alternate node tests/release-bindings.mjs --staging
PACKBOAT_CHANGE_DATABASE=staging_approval_alternate node tests/release-bindings.mjs --staging --apply-change
node tests/release-bindings.mjs --staging --restore
```

For the failure case use a separate disposable grant, add `--expect-recovery` to the switch command and stop only the new candidate for that grant before readiness. An interrupted startup may leave data in the target. Packboat preserves it and refuses to bootstrap a populated database again.

## Local ARM64 observation

The [recorded run](observation.json) used the same immutable Phase 6.4 release throughout. We interrupted a disposable candidate and verified the original server recovered on its existing port. We then switched Staging to its empty alternate, published and executed a fresh approval, restored the original and returned to the alternate. The ACS witness read back the matching output and decision in each case. PostgreSQL checks found the tested versions and executions only in their intended databases. Development retained its container, start time, database and earlier result. Release receipt, lock, requirements and build receipt hashes were unchanged.

Browser checks included cancellation, a narrow viewport, invalid confirmation, replay, current and foreign database refusal, cross-environment confirmation refusal and reload. The application-specific workflow checks use the ACS fixture. Packboat uses the supplied consumer IDs and readiness endpoint.

This local pilot changes one shared PostgreSQL binding for one server. It retains one previous container, requires a short interruption and provides no data migration or database backup. Stopping either disposable PostgreSQL container loses its data. We exercised automatic recovery after a failed candidate start. Recovery after a runner process crash was not injected.
