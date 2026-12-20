# 0008 · Image build providers

**Status** · Owner-approved direction, 20 December 2026. SDK integration is deferred.

A Packboat project can start from an existing image or request a custom build. The current [runner](../../../src/Runner/Runner.csproj) references Nuplane.ImageBuilder. Rivetline already owns recipe execution, package resolution, locked replay and image production. Maintaining separate implementations would make it harder to reproduce the same build from Studio and Packboat.

Keep project history, access, approvals and deployments in Packboat. For custom builds, introduce a small Packboat-owned provider interface with the Rivetline SDK as the first implementation. Preserve the existing-image path for artifacts produced elsewhere. A CLI-only integration would add process coordination. Referencing the SDK across the product would couple project and deployment code to its model.

Phase 5.9 exercises [artifact exchange](../../reviews/interactive-import/README.md) only. Packboat reads verified build outputs from an explicitly connected local Studio. Packboat never requests a build in this pilot. Other placements can still import standalone requirements or deploy compatible registry images. A registry image without declared requirements needs its own deployment inputs.

Replacing the legacy builder will require preserving existing review, lock, verification and publication evidence. That migration is independent of the pilot and Elsa 4 GA.
