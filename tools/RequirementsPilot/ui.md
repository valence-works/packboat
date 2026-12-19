# Phase 5.6 · Review a local connection change

An organization owner opens the deployment for Purchase approvals in Development. The local operator has staged one explicit database change in the runner grant. Members can inspect the current assignments. Only the owner can review and apply the proposal.

Use the existing placement page and panel styles. A separate connection editor would expose resource management and make it harder to keep the application and environment in view. For registered pilot placements replace the empty berth panel with the following flow.

1. Show application, environment, current connections and **Review change**. If already applied, show the current bindings without offering a redundant restart.
2. Show each consumer, current and proposed database, restart impact, automatic recovery and its limits. Keep image identity in details. Cancel returns to the current view without changing anything. Apply requires a fresh explicit confirmation.
3. Disable repeated actions while waiting. Reject stale reviews before stopping. Offer a fresh review after drift or verified recovery. If status cannot be established, offer a status check and direct the operator to inspect the local deployment before retrying.

Prove the signed-in journey on desktop and narrow screens. Check organization isolation, permissions, stale review refusal, a failed startup with automatic restoration, successful application and reload against the same image. Check workflow and decision persistence in PostgreSQL. No hosted deployment, production migration or Elsa GA changes.
