# Packboat application review

These are browser captures of Packboat. Each review identifies its staging or controlled local environment. The main walkthrough uses Acme Engineering. The stopped Berth and project-growth sequence use the isolated Pilot Engineering end-to-end fixture. The same navigation, entity artwork and project context carry across World, Harbor, Workbench and Marketplace. The owner approved the application-wide visual direction on 2 December 2026. Workspace members enter World after signing in. Operators without an organization open organization setup. [Review pull request](https://github.com/valence-works/packboat/pull/30) · [Visual milestone](https://github.com/valence-works/packboat/issues/17)

## Monitoring change preview

These staging captures show the same proposed change for Hello service. Harbor places the proposed monitor and connection next to the existing application. Workbench lists their dependency order, outstanding requirements and data policy. The [staging review checkpoint](../../product/history.md#http-monitoring-change-preview--2-december-2026) gives the qualified revision and read-only verification. [Harbor construction](monitoring-preview-harbor.jpg) · [Workbench review](monitoring-preview-workbench.jpg) · [Compact Harbor](monitoring-preview-compact-harbor.jpg)

## World

![An empty teal sea, a Create environment action and an inspector showing zero environments](world-empty.jpg)

The opening view follows the empty-workspace reference. Its count and selection come from a layout stored in this browser for the signed-in user and organization. Create an island, choose an accessible project and use **Enter Harbor**. Reloading preserves the island. Real environment provisioning is a future capability. [Created island and project link](world-island.jpg)

## Connected Harbor business map

![A selected service placement in the conventional business map and its recorded deployment](business-map-placement.jpg)

These captures use the signed-in application and persisted SQLite records from a controlled deployment fixture. The owner can follow the exact recorded deployment. A developer can follow assigned feeds and registries to their configured consumers. Filtering by organization environment is independent of the personal Harbor layout. The phone capture is 320 CSS pixels wide. [Configured project dependencies](business-map-project.jpg) · [Phone layout](business-map-compact.jpg) · [Owner configuration](system-configuration.jpg) · [Typed REST contract](../../api/connected-system.md)

## Register an existing Container App

In **Workbench → Releases → Deployments**, the owner can inspect a configured app before any deployment is recorded. The [registration review](registration-review.jpg) shows which organization and provider resource will be linked. The [saved receipt](registration-receipt.jpg) records the owner and time. Both are actual signed-in SQL Server browser captures of a stopped Container App supplied by the controlled provider fixture. The test compares deployment history and provider writes before and after confirmation. [Operator instructions](../../../docs/guide.md#register-an-existing-container-app) · [Browser journey](../../../tests/hosted-registration.mjs)

## Harbor

![A modular coastal district and the inspector for its running Docker container](harbor.jpg)

The Harbor takes the main workspace and places its inspector alongside it. The scene uses connected terrain, streets and quay pieces with separately positioned facilities and a sleeping cat. Project, image inventory and container observations determine which operational controls are available. The process state and HTTP readiness have separate readings. The additional waterfront bay is a layout preview. [Overview and extended quay](harbor-extended.jpg) · [Phone layout](harbor-phone.jpg) · [Illustrated Berth state comparison](berth-studies.jpg)

The same permanent station keeps its container when Docker reports **Stopped**. Removing that instance leaves a vacant pad. Creating a second image project in Workbench adds a second Workshop. The first Workshop keeps its identity and place, and the Supply Depot continues to represent the assigned feed. [Stopped container](harbor-stopped.jpg) · [Before project creation](project-growth-before.jpg) · [After project creation](project-growth-after.jpg)

## Marketplace

![Six illustrated sample ingredients with Elsa 4, Aster and CShells selected in the recipe](marketplace.jpg)

The catalog follows the six-card reference with a searchable grid, category filter, cream artwork wells and a recipe inspector. The inspector identifies versions, dependencies and configuration as unresolved. **Review draft recipe** works on this page. The **Package library** link opens the authorized project where real build input is reviewed. [Phone layout](marketplace-phone.jpg)

The signed-in Cargo Yard can open a review for one exact publication from either a button or a native drag. A failed Docker launch remains selectable by launch ID. Its record preserves the digest, reviewed inputs and diagnostic. [Map launch review](harbor-launch-review.jpg) · [A real failed launch](harbor-failed-launch.jpg)

The registry facility captures use the real Portal, worker and database with a controlled Azure provider. The preview shows the resolved cloud scope and waits for explicit apply. The resulting facility lists projects assigned to the resource. [Registry preview](harbor-registry-preview.jpg) · [Provider operation](harbor-registry-created.jpg) · [A consuming project](harbor-registry-consumer.jpg)

The Applications catalog opens a template for an upstream Orchard Core CMS image. This capture shows the running Blog after first-run setup on native Linux amd64. The HTTP probe reported Healthy, and the inspector shows its reviewed volume and SQLite path. [Running Orchard Berth](orchard-berth.jpg) · [Native Docker and Chromium run](https://github.com/valence-works/packboat/actions/runs/46807560453)

## Workbench and shared surfaces

![A real build plan showing the project’s image ingredients, build action and operation history](workbench.jpg)

The Workbench uses the same rail, breadcrumb, palette and entity illustrations for a project’s technical work. The Package library shows actual versions and checksums, and project rows open the underlying resource. The Release Workshop presents the existing commands and draggable cargo in the same visual language. [Package library](packages.jpg) · [Project list in light appearance](projects-light.jpg) · [Release Workshop](release-workshop.jpg)

## Extending the visual language

| When adding a surface | Use |
| --- | --- |
| A signed-in route | Use the shared shell, preserve organization and project in its links, label the active destination and provide a breadcrumb. Keep World and Workbench one click apart. |
| A resource list or inspector | Use the same typed entity icon at list and detail sizes. Put its accessible name on the link or control. Use native buttons, fields and technical text for the action or value. |
| A catalog, empty state or pending operation | Give the user a specific next action. Use the actual API result to select the state and label local drafts in place. |
| Runtime status | Show process state and readiness independently. Keep the durable container identifier and image digest available to inspect. Use a written status beside each semantic color. |
| A theme or narrow viewport | Use the surface, text, action, focus and state tokens. The inspector follows the primary surface on narrow screens. Honor the existing light, dark and system preference and reduced motion. |

The reusable components are `WorkspaceShell`, `WorkspaceLink`, `Panel`, `Inspector`, `EntityIcon`, `StatusBadge` and `EmptyState`. The art manifest records source bounds, anchors, footprints and connections for the supplied artwork. The construction study describes projection, layout ownership and rendering options. [Tokens](../../../src/Web/src/design/tokens.css) · [UI components](../../../src/Web/src/design/Primitives.tsx) · [Asset sizing and Berth registration studies](../../../src/Web/src/design/art/README.md) · [Asset manifest](../../../src/Web/src/design/art/art.ts) · [Construction architecture](../artisan-harbor/construction-architecture.md)

## Hosted Berth

The Cargo Yard opens the exact publication in the hosted Berth for target and digest review. This signed-in browser capture uses the real portal and worker with a controlled Azure provider. The provider ran the selected image on Docker, and the browser opened its declared `/demo/hello` route over HTTPS. [Review the target](hosted-release-review.jpg) · [Inspect the serving revision](hosted-berth.jpg)
