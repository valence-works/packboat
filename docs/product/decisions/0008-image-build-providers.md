# 0008 · Image build providers

**Status** · Owner-approved direction, 20 December 2026. First SDK provider implemented locally. For stock projects, [0018](0018-rivetline-runner.md) replaces it.

A Packboat project can start from an existing image or request a custom build. Keep project history, access, approvals, publication and deployment in Packboat. Route custom assembly through a small [Packboat-owned interface](../../../src/Runner/IImageBuildProvider.cs). Only the [Rivetline adapter](../../../src/Runner/RivetlineBuildProvider.cs) uses SDK types. Both runner entry points use the same adapter. This keeps SDK changes local and avoids a separate CLI process for building.

1. Packboat retains the existing review and downloadable inputs. Nuplane.ImageBuilder still provides the plan-only NuGet resolution and identifies dependencies supplied by the stock host. On build, the runner rechecks the approved profile with the pinned base and local package snapshot.
2. Rivetline 1.0.0 assembles one target with the exact baked inventory and settings. The adapter checks the receipt against that request. The SDK creates its own distribution lock at assembly time. The reviewed Packboat lock remains the input to this step.
3. Packboat checks the OCI archive hash and Docker image identity, verifies the stock host offline and saves the verified candidate. Publication remains an explicit operation. The registry returns the deployment digest.

The [local proof and replay instructions](../../reviews/rivetline-build/README.md) describe the storage and tool requirements. Moving plan-only resolution to Rivetline would require equivalent review and host-package evidence. This change leaves that decision open.

[Phase 5.9](../../reviews/interactive-import/README.md) consumes completed Studio artifacts. That path and existing registry deployments never invoke the build provider. A registry image without declared requirements needs its own deployment inputs. This integration is independent of Elsa 4 GA.
