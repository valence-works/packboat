# 0018 · Build and verify with Rivetline

Approved on 23 December 2026 for [#123](https://github.com/valence-works/packboat/issues/123). This replaces the builder selection in [0001](0001-independent-hosts.md). Its independent host and feature boundaries still apply.

## What the developer reviews

Packboat selects the project inputs, authorizes feed access and records where each archive came from. Rivetline prepares a lock against the selected platform of the pinned host. The complete restore graph and archive checksums travel with the plan. Host-provided transitive packages stay available for replay without being copied into the runtime profile. An explicit package selection stays in the image.

An automatic update starts with the baseline archives. If it needs another dependency, changes an archive or conflicts with the host, a developer must review an explicit build.

## What can be published

Rivetline rebuilds from the accepted lock and the saved package feed. CShells owns the stock host and resolves named values at runtime. Packboat requires a healthy container with networking disabled, checks its image identity against the build receipt and keeps the verified archive for publication. A failed check leaves no publishable archive.

## Cutover

Start the unreleased application with an empty application store and matching empty artifact storage. Stop submissions and workers before resetting the selected installation. For Azure, [drain dispatched Batch work and isolate the new artifact storage](../../../deploy/azure/README.md#pre-release-cutover-to-rivetline) before restarting. Keep identity configuration, deployment infrastructure, unrelated test environments and published images intact. The application has no legacy plan reader or automatic deletion on startup.
