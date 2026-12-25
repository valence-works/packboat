# Packboat product review

Start here for a discovery conversation or architecture review. [Roadmap](roadmap.md) gives the order of work, which areas need the owner's approval and when each step is done. [Vision](vision.md) defines the approved product boundaries. [Implementation checkpoint](checkpoint.md) gives the last examined revision, evidence and next question. The [decision register](decisions/README.md) records why a boundary exists. The [field guide](https://packboat-field-guide.sfmskywalker.chatgpt.site/) illustrates the experience.

## Bring the implementation into the conversation

1. The implementer updates the checkpoint in the PR that changes behavior. Record the base commit, PR and issue, what a user can do, what ran and where, and what remains uncertain. Link the relevant code, test, run or signed-in screenshot. After qualification, record the resulting main and staging evidence in the issue or checkpoint. An older checkpoint remains legible through Git history.
2. The owner gives a reviewer, including ChatGPT, a link to this page and the checkpoint at a **particular commit**. A reviewer with repository access can open those links. For a reviewer without repository access, share the files at that revision plus the cited diff and sanitized evidence. Keep private operational data and credentials out of the packet.
3. The reviewer follows the affected journey from the current product through its API and tests. Post findings in the linked issue or PR with the revision reviewed, observed behavior, evidence, uncertainty and one concrete question. A response in chat can be brought back by the owner. Distinguish a proposal, a human decision, a merged change and a qualified deployment.
4. The owner resolves consequential choices in the issue or PR. Record the accepted choice, alternatives, consequences and evidence in a decision record. The implementer links it from the roadmap or checkpoint and ships the smallest verifiable increment. Routine implementation details stay in the PR.

## Two-portal review

> Open the [two-portal staging checkpoint](../reviews/two-business-portals/README.md#azure-staging-releases) at this revision. Compare the dependencies both portals load with the settings and release records each owns. Follow the Beacon upgrade while Linden is still on its original revision. Which evidence shows the same capability was reused, and which proves the releases were independent?

## Orchard outage review

> Open the [Orchard incident staging checkpoint](../reviews/orchard-severity/README.md#signed-in-staging-review) at this revision. Compare heartbeat #6 with heartbeat #7 on the three surfaces. Which measurements justify the change from Critical to Recovered? Which dependency would need an independent observation before its health could be stated? Trace the answers through [decision 0006](decisions/0006-observed-severity-and-impact.md) and the [original run](../reviews/orchard-severity/observation.json).

## Approval and recovery review

Open the [connected monitoring review packet](../reviews/connected-monitoring/architecture-review.md) for the exact revision, rendered execution, retained receipts, compatibility evidence and questions about reconnection.

> Open the [implementation checkpoint](checkpoint.md) at the reviewed revision. Trace the HTTP binding from its [approved inputs](decisions/0004-connected-monitoring.md) through the [worker](../../src/Worker/MonitoringExecutionService.cs) and its [signed-in recovery proof](../../tests/connected-monitoring.mjs). Which evidence distinguishes a stopped application, a connection whose acknowledgement was lost, and a replaced provider object? Identify which states the original owner can retry and which require a new review.

Compare the [#50 recovery timeline and screenshots](../reviews/connected-monitoring/recovery/README.md) with the operator’s [action receipts](../reviews/connected-monitoring/recovery/receipt.json). The stage and Docker checks each identify the environment they exercised. Connected-service qualification and its impact on other workloads belong to [#51](https://github.com/valence-works/packboat/issues/51) and [#52](https://github.com/valence-works/packboat/issues/52).
