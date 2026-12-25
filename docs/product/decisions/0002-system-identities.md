# 0002 · Organization identity and configured relationships

**Status.** The owner approved persistent identities and a conventional read-only business map on 2 December 2026. The first implementation uses the existing EF Core databases, organization membership and project permissions. [Identities](https://github.com/valence-works/packboat/issues/44) · [Business map](https://github.com/valence-works/packboat/issues/45)

**Context.** World currently stores personal islands in browser storage and links each to an accessible project. A project can consume an explicitly assigned feed or registry. Hosted releases have a recorded operation, an immutable publication and a separately observed provider revision. Organization-wide external OCI deployments may have no source project. [World](https://github.com/valence-works/packboat/blob/7616841/src/Web/src/workspace/World.tsx) · [Workspace configuration](../../../src/Portal/WorkspaceEndpoints.cs) · [Hosted observations](../../../src/Portal/HostedBerthEndpoints.cs) · [External OCI](../../../src/Portal/OciRuntimeEndpoints.cs)

**Decision.** Give environment and logical service their own organization-scoped identities. An explicit placement records which project realizes one service in an environment and may reference an exact authorized deployment. Several environments can point to the same logical service. Enforce organization and concurrency boundaries in storage and commands. An existing installation acquires its new associations explicitly. Historical browser islands remain personal navigation shortcuts. Existing project/feed and project/registry IDs supply configured edges immediately.

| Information | Authority and interpretation |
| --- | --- |
| Intended association | Persisted placement and its revision. A project selection alone neither deploys nor adopts infrastructure. |
| Configured dependency | Explicit assignment by ID. Display the consumer and type. Unassigned resources have no edge. |
| Recorded deployment | Exact authorized operation, publication and image at completion. Historical success can survive later replacement. |
| Live provider state and readiness | Existing scoped runtime/hosted observations with timestamps and unknown/unavailable outcomes. A map read can link to these facts without inventing health for a logical service. |
| Presentation | Scene coordinates, layouts, filters, selected node and camera. No placement in the drawing can create a configured relationship. |

**Alternatives and consequences.** Promoting every personal island into an organization record would silently share personal choices. Using a project ID as the logical service ID would collapse distinctions among a service, its source and its deployments. Existing relational keys and queries support the first typed edges and both current database providers. A general graph datastore, arbitrary user-defined edges and automatic cloud adoption need evidence beyond this use case. The first project association does not identify every direct OCI deployment. A future target binding requires a matching scoped contract.
