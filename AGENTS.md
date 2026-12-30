# Working on Packboat

Start at the [product review guide](docs/product/README.md). Read the [roadmap](docs/product/roadmap.md) for the order of work and the areas that were frozen. Unless the owner asks, do not add features to one of those areas or start a feature the roadmap does not schedule, even when an issue for it is open. Bug fixes, security fixes, tests and small cleanups are always welcome. Ask the owner before renaming Nuplane or removing code of those areas. Read the current checkpoint, linked issue and applicable decisions, then compare them with the current branch, merged PRs and actual contracts before changing behavior. Include evidence and update the checkpoint for a substantive delivery. Follow the [README test commands](README.md#exercise-the-first-slice). Request owner review for consequential product or architecture choices and visual direction changes.

## Task-first UX design

Design around the user's job, not the underlying domain model, database schema, API endpoints or feature/module boundaries. A resource editor or CRUD screen is not automatically a usable experience.

Before nontrivial UI work, document briefly in the issue/spec:
- Who is using it, what they are trying to accomplish, their starting context and observable successful outcome.
- The shortest coherent journey: decisions, primary action at each stage, information needed now versus details that can be revealed later, and what should remain visible when navigating.
- Alternative layouts or interaction patterns where genuinely useful; choose a pattern based on the task, not a preference for tabs, wizards, tables or cards.
- Normal and relevant empty/loading/error/recovery, permission/read-only and cancellation states, including draft/selection preservation and explicit confirmation for consequential actions.
- Outcome-based acceptance criteria that can be demonstrated in the actual application.

Reuse the established design system and navigation, but compose them around the task. Give the primary action and decision-critical information a clear hierarchy. Avoid dumping unrelated fields into one form, exposing internal jargon by default, or forcing users to understand backend relationships to complete a routine job. Preserve precise technical detail and advanced controls through contextual disclosure. Do not alter domain contracts just to fit a screen without an explicit architecture decision.

A row or card that opens something is clickable as a whole, not only its title. Give the row the class `pb-open` and its one real link `pb-open-link`. Other links and buttons in it keep working on their own. Leave this out when a row has several equal actions, has nothing to open, or only leads out of Packboat.

For meaningful interaction changes, sketch the journey/layout before implementing and validate it against the current product and real contracts. Obtain owner review for consequential product or visual direction choices according to existing rules. After implementing, exercise the end-to-end task in the actual rendered application; inspect screenshots and relevant keyboard, responsive, and recovery behavior. Report observed evidence, limitations and any unverified states. A green component test or a working API is not proof that the UX succeeds. Keep the effort proportionate; minor fixes do not require a new design document.

## Cross-harness coordination (Issue Bus Lite v1.0)

For owner-approved coordination scope, read the [canonical AGENTS.md](https://github.com/elsa-workflows/.github/blob/973da9e57dacfef46249122ca99748bfd3c5e8b1/AGENTS.md), [pinned Issue Bus Lite protocol](https://github.com/elsa-workflows/.github/blob/973da9e57dacfef46249122ca99748bfd3c5e8b1/coordination/PROTOCOL.md), and [onboarding and rollout](https://github.com/elsa-workflows/.github/blob/973da9e57dacfef46249122ca99748bfd3c5e8b1/coordination/ONBOARDING.md). Preserve all current local instructions, exact historical claims, human assignments, approved role/decision rights, review and CI gates, and explicit owner exceptions. The reference is documentation adoption only; no activation, permission, identity, reviewer, merge or release authority is implied. Owner-verified registry, applicable compatibility pilot, reconciliation and explicit repository-scoped restart are required before new v1 writer/reviewer activation. Preserve existing work and holds; do not create competing branches, PRs or claims.

Retain the product-review guide, linked decision and checkpoint, required owner review and actual rendered product/UX acceptance. Preserve the allocated #117 work and #118 branch/PR/checkpoint; this adoption does not transfer custody.
