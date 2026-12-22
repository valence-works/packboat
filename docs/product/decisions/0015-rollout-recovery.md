# Recovery after a partial rollout

Local pilot decision, 22 December 2026. A current workspace owner can approve recovery after reviewing the actual services. An operation must never depend on the continued availability of a former owner. This decision covers named environment changes. The older connected monitoring approval rules remain scoped to monitoring.

## Operator journey

The owner opens Shared settings, Shared secrets or the server's Shared connection. Keep the environment and operation visible. Show the previous and proposed revisions, service names and the results of readiness checks. A failed second replacement leaves the first visible and stops further work. Loss of authority stops dispatch even when the remaining step would be cleanup. An already dispatched service action can finish.

Offer **Review recovery** inline. Show which exact containers are running, which are stopped, and the intended result for every affected service. A confirmed change keeps its new launches. Before commit, restore the previous launches where permitted. Never restart a reported credential. Require an explicit action to proceed and allow cancellation without changes. Report an unavailable or changed review in place. Retain the original and recovery approvals in the operation history. A retry of the original change requires a fresh review.

## Boundaries and proof

The portal checks the current owner and issues a short-lived review for the actual state. The local worker checks membership, owner generation and destination again before each runner action. A missing, delayed or stale decision stops the runner. The journal and history contain identities and results only. Recovery rechecks the inspected containers, catalog, deployments and grants, tolerating the operation's own recorded progress.

Test a real second-service failure, changed owner between replacements, a stale recovery ticket, cancellation, a runner restart and a fresh approval from a different owner. Inspect keyboard and narrow views. Verify original data, identity, unchanged overrides, readiness, scoped access and redaction. No external targets or changes to running preview deployments.
