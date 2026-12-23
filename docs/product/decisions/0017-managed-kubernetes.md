# 0017 · Readiness for an existing Kubernetes namespace

23 December 2026. Local implementation of the agreed Kubernetes readiness milestone. Extends [the local runner](0010-kubernetes-runner.md) and [existing database grants](0016-kubernetes-bindings.md). Cloud use needs separate approval.

## Deployment manager journey

Open one saved application. Choose the operator's namespace in the existing target selector. Keep the diagram visible. Choose database access. For a managed target, explicitly consent to continuous operation when a saved restart rule would otherwise stop a container. Preserve that rule in the saved version and on Docker. Changing targets clears this choice.

Review deployment → check the namespace, permissions, isolation baseline, images and platform, database assignment, resource budget and recovery → deploy → observe each service. Keep the review next to the create and retain details. An extra wizard would hide the application. During checks disable duplicate submissions. Report safe, actionable blockers in place, keep edits, and allow cancellation. A failed or stale approval needs a fresh review. Read-only users can inspect progress without gaining deployment authority.

## Operator boundary

The existing runner has an explicit managed mode. It uses only an operator-specified HTTPS API, CA, rotating token, namespace, Linux platform and image delivery configuration. A browser cannot provide those settings. Preserve the existing local Pod mode by default. Use one-replica Deployments for continuously running services in managed mode, with no overlapping updates, private Services and bounded CPU and memory. Keep the runner's ownership journal and Kubernetes UID deletion checks. Credentials for pulling images stay with the cluster. A registry mirror may change location but never the approved repository or platform digest.

Verify an operator-owned ingress deny policy before creating managed workloads. Limit application ingress to declared callers and ports. The operator owns database access and additional network rules. Policy objects alone cannot establish that the CNI enforces rules. Test permitted and denied traffic separately.

## Acceptance

Use disposable local clusters only. Review and launch one saved Harbor Supply v1 on Docker and Kubernetes. Prove a real private pull without preloading the workloads, correct image digests, database writes, MQTT, recovery from Pod loss, failure diagnostics and independent cleanup. Exercise permission and isolation blockers, stale review, keyboard and narrow screens. Leave remote AKS, public endpoints, provisioning and rollout on hold.
