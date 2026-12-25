# Expandable Harbor districts

**Historical study.** The measurements below describe the first Artisan Harbor milestone. The Connected Harbor adds separate organization-scoped service and environment identities and explicit associations to projects. A personal World island can still open a project without becoming a shared environment. [Identity decision](../product/decisions/0002-system-identities.md) · [Implementation checkpoint](../product/checkpoint.md)

**Keep the street small as project inventory grows.** Two physical Workshops can identify two projects. A searchable directory opens every additional visible project by ID. The next useful facility detail is the set of consumers of an assigned package feed. Two real projects in the same organization already share one. [District issue](https://github.com/valence-works/packboat/issues/24)

## What the walkthrough established

The authenticated SQLite walkthrough created two project associations in Pilot Engineering. `hello-host` and `managed-host` had different project IDs and the same assigned feed ID. `managed-host` also had explicit base-image and registry resource IDs and a named destination repository. A project can publish to its development destination without an explicit organization registry assignment. The registry facility lists a consumer when its project explicitly references that registry resource ID. [Project growth screenshots](../reviews/handcrafted-portal/README.md) · [Registry consumer projection at the reviewed revision](https://github.com/valence-works/packboat/blob/7405492addbc6abb67fa05abc875972ed0c9e393/src/Portal/WorkspaceEndpoints.cs#L35-L54)

| Layer | Identity and observed capacity |
| --- | --- |
| Organization | The server resolves membership using issuer and subject. Current membership makes the organization’s projects visible. Owners can see all organization registries. A member can see registries assigned to visible projects and their configured consumer repositories. |
| Environment | Three local preview IDs linked to two real projects. *Workshop development* and *Workshop preview* both opened `hello-host`. *Managed delivery* opened `managed-host`. These placements are browser metadata scoped to the signed-in subject and organization. A durable shared environment identity, environment ACL and provider bindings remain open design questions. |
| District | Two authorized projects occupied different road-connected footprints. Session placement hints kept their slots through reloads. Additional projects stayed in the directory. Project-specific quay layouts can expand to 64 bays. At the maximum, the mesh contained 6,576 cells and 63 unassigned Berth footprints. |
| Runtime | Both previews linked to `hello-host` read the same organization/project Berth URL. The other project has its own Berth journal. The direct-OCI deployment flow uses a separate, organization-scoped slot. The application measures runtime occupancy per slot. Provisioned runner and target capacity continue to govern execution as the layout grows. |

[Environment and project navigation](https://github.com/valence-works/packboat/blob/7616841/src/Web/src/workspace/World.tsx) · [Membership query](../../src/Portal/PortalFeature.cs) · [District geometry](../../src/Web/src/harbor/district/scene.ts) · [External runtime scope](../../src/Portal/OciRuntimeEndpoints.cs)

![Three authenticated environment previews with independent selections and two linked projects](district-environment-links.webp)

### Inventory and unavailable resources

A browser test kept the two server-backed projects and supplied 1,000 additional rows through a controlled visible-project response. Two Workshop markers remained on the map. The Harbor directory and workspace switcher each rendered at most 12 project links at a time. Searching the last ID returned the exact Workbench URL. Restoring the server response made the removed ID’s Harbor link show an unavailable facility. The test recorded zero API writes. This measures client behavior with 1,002 visible rows. Server-side pagination and an organization-wide throughput limit were outside this measurement. [Browser test](https://github.com/valence-works/packboat/blob/dd80f6f/tests/district-discovery.mjs)

![Authenticated Harbor with both real projects and an ID search across 1,000 controlled overflow records](district-large-inventory.webp)

The registry facility takes its consumer list from `project.RegistryId == resource.Id` inside the visible organization/project set. The controlled provider test grants a consumer an assignment, reads its repository, withdraws it and reopens the facility. The same fixture exercises explicit provider review and apply, failure and stale plan input. [Registry workstream](https://github.com/valence-works/packboat/issues/23) · [Provider fixture and assertions](../../tests/registry-facilities.mjs)

### Next facility decision

Extend Supply Depot inspection with a membership-scoped feed-consumer read using the project’s existing `FeedId`. A developer should be able to select a feed, see its configured projects and open the exact Workshop. A shared feed stays one organization resource when seen from several projects. A member who loses access should get an unavailable selection. Provisioning a feed, runner or database requires its own supported command and review. A shared cross-user environment layout would need an owned environment entity, placement persistence and independent authorization before it could represent operational topology.
