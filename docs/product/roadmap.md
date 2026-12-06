# Connected Harbor roadmap

The next milestone lets an operator manage a system of connected services across environments. GitHub tracks delivery state and dependencies. This page records the ordering and what would satisfy each milestone. The [checkpoint](checkpoint.md) identifies current work. [Epic and historical evidence](https://github.com/valence-works/packboat/issues/15) · [The Connected Harbor](https://github.com/valence-works/packboat/milestone/2)

## Delivered baseline

| Journey | Evidence and extent |
| --- | --- |
| Publish and operate a digest in Harbor and Workbench | [First milestone](https://github.com/valence-works/packboat/milestone/1), [selection and Docker recovery](https://github.com/valence-works/packboat/pull/36) |
| Bring a compatible OCI image or deploy Orchard with persistent data | [External image](https://github.com/valence-works/packboat/pull/37), [local Orchard and native amd64 proof](https://github.com/valence-works/packboat/pull/39) |
| Provision registry and browse topology | [Azure integration](https://github.com/valence-works/packboat/pull/13), [controlled provider flow](https://github.com/valence-works/packboat/pull/38), [browser-local layout and actual project associations](../discovery/expandable-districts.md) |
| Deploy to an authorized Container App and inspect provenance | [Hosted Berth and publication Blueprint](https://github.com/valence-works/packboat/pull/42), [lost confirmation and rollout overlap](https://github.com/valence-works/packboat/pull/43), [resulting-main CI](https://github.com/valence-works/packboat/actions/runs/46879431317) |

## Current delivery state · 2 December 2026

All six P0 issues have implementations on `main`. Owners can compare one service across environments, inspect its actual feed and registry assignments, and register an existing Container App after review. Orchard uses a versioned template, protected image distribution has a runnable local proof, and the host compatibility decision identifies the supported composition boundary. [Delivery evidence and review questions](checkpoint.md) · [Architecture decisions](decisions/README.md)

The [first #50 increment](decisions/0003-deployment-change-preview.md) projects a versioned monitoring change in Harbor and Workbench. The [Docker implementation](decisions/0004-connected-monitoring.md) adds explicit target binding, owner-approved execution and recoverable action receipts for an anonymous HTTP monitor. The [completed #50 recovery proof](../reviews/connected-monitoring/recovery/README.md) follows the same monitor and history through a failed HTTP binding, worker replacement and a lost relay acknowledgement. Version 2 approvals cover automatic relay reconnection after the same application container restarts. A replacement needs a new review. [Operator evidence and architecture review](../reviews/connected-monitoring/README.md)

The [real application qualification](../reviews/connected-monitoring/applications/README.md) exercised Orchard with PostgreSQL and Uptime Kuma with its own retained SQLite history. Kuma setup uses the upstream dashboard. [#51](https://github.com/valence-works/packboat/issues/51) carries the resulting timestamps, service identities, dependency evidence and retained data into Harbor, Workbench and the Business map via a [versioned observation](decisions/0005-connected-service-observations.md). The [signed-in staging checkpoint](../reviews/connected-services/README.md#signed-in-staging-review) compares all three surfaces with the original Docker record. The [cross-host proof #53](https://github.com/valence-works/packboat/issues/53) qualified one Aster.Core prototype in a custom host and an Elsa 3.9 host. Both recovered their own records after container replacement. [Runtime receipt](../cross-host-capability.md) [#54](https://github.com/valence-works/packboat/issues/54) exercised two independent Azure staging upgrades with shared Aster.Core bytes. [Release evidence and measured reuse](../reviews/two-business-portals/README.md#reuse-measured-on-linux-amd64)

[#52](https://github.com/valence-works/packboat/issues/52) qualified timestamped severity and directed dependency impact for the Orchard outage across all three views. The signed-in checkpoint compares the original planned stop, two independently corroborated failures and direct Blog recovery. [Staging review](../reviews/orchard-severity/README.md#signed-in-staging-review)

## Approved delivery order

| Priority and work | Dependency and acceptance |
| --- | --- |
| P0 [durable identities](https://github.com/valence-works/packboat/issues/44) → [read-only map](https://github.com/valence-works/packboat/issues/45) | Record and compare one service in two environments. Show configured edges and exact targets, preserve selection across views, prove tenant isolation, restart and keyboard access. |
| P0 [versioned templates](https://github.com/valence-works/packboat/issues/46) | Reuse Orchard's approved artifact, settings, readiness and volume behavior through a reusable declaration. Verify earlier deployments. |
| P0 [shared host compatibility](https://github.com/valence-works/packboat/issues/47) | Audit actual metadata, activation and version limits. Record a minimum boundary and a testable second consumer. |
| P0 [protected distribution](https://github.com/valence-works/packboat/issues/48) and [existing-resource registration](https://github.com/valence-works/packboat/issues/49) | Prove scoped push/pull of the same artifact. Discovery can read authorized resources. Adoption needs a reviewed action and a stale-target check. Registration builds on durable identity. |
| P1 [Deployment Blueprint and preview](https://github.com/valence-works/packboat/issues/50) → [connected services](https://github.com/valence-works/packboat/issues/51) → [severity and dependency impact](https://github.com/valence-works/packboat/issues/52) | Build on identities, map, templates and distribution. Validate actual compatible Orchard Core, PostgreSQL and Uptime Kuma configurations. Prove a reviewed binding change, persistent data, partial failure, recovery and consistent observations across views. |
| P1 [cross-host capability](https://github.com/valence-works/packboat/issues/53) → [two business portals](https://github.com/valence-works/packboat/issues/54) | Use the compatibility audit and protected distribution to exercise the same capability version in two independent hosts. Repeat deployment and upgrade for two customer configurations. Measure reuse outside Packboat core. |
| P2 [delivery maturity](https://github.com/valence-works/packboat/issues/55) | After the connected proof, qualify promotion of exact artifacts, settings comparisons and approvals, backup/restore and rollback limits. |

**Milestone acceptance** requires two or more deployed and connected services on a controlled target, identities that survive refresh, an explicitly reviewed dependency change, an observed failure and recovery, matching observations across the three views, and preserved build/publish/runtime paths. A provider fixture qualifies only the contract it exercises.

## Focused Build Plan and configuration workstream

Owner-prioritized before the broader #64 operations UX and #67 Architecture Explorer; the Connected Harbor's deployment engineering continues independently.

| Order | Work and gate |
| --- | --- |
| P0 [#72 package discovery](https://github.com/valence-works/packboat/issues/72) | Task-first package/version selection, shared profile draft, manifest review; design [PR #73](https://github.com/valence-works/packboat/pull/73). |
| P0 [#77 sparse configuration](https://github.com/valence-works/packboat/issues/77) | Correct required-inference and default-backed overrides, coordinated with [upstream metadata](https://github.com/elsa-workflows/elsa-specifications/issues/6); independent of bindings. |
| P0 [#79 architecture](https://github.com/valence-works/packboat/issues/79) | Reuse proven Elsa composition and shared resource semantics; decide generic metadata, native projection and environment/runtime boundary. |
| P1 [#78 shared connection](https://github.com/valence-works/packboat/issues/78) | After #79, prove one PostgreSQL connection across supported consumers, explicit exception, secure runtime binding and existing artifact lifecycle. |
| P1 [#76 capability-first journey](https://github.com/valence-works/packboat/issues/76) | Design alongside #72/#79; implement with #77/#78; default-backed feature activation, named integrations, intentional customization, reproducible review. |

[Workstream epic #75](https://github.com/valence-works/packboat/issues/75) · [Product and architecture proposal](../discovery/feature-configuration.md). No delivery claims yet. Reuse the existing package discovery design and deployment/resource graph. Keep #50/#51's approved connected deployment work independent.

## Parallel design review

The [operations experience study #64](https://github.com/valence-works/packboat/issues/64) covers a compact overview, resource inventory, environment comparison, release review, activity and the business map. The initial map and its typed API are available today. The proposed screens reuse the same resource identities, permissions and operations. Design changes return to the owner for visual review. [Working map screenshots](../reviews/handcrafted-portal/README.md#connected-harbor-business-map)

## Discovery horizon

Writable Application Blueprint, reusable configured bundles, additional artifact handlers, preview environments, more catalog entries, SDK/events, optional Godot rendering and avatar customization, and AI-assisted summaries or draft plans each need a demonstrated consumer. Licensing and repository visibility require separate owner decisions.
