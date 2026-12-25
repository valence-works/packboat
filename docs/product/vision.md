# Product vision

Packboat makes DevOps simple. Developers, operators and application creators compose an application, deploy it to their own infrastructure and manage it from one place. The [roadmap](roadmap.md) gives the order in which this gets built.

Artisan Harbor makes a real working system visible as an inhabited coastal town. A conventional business map and Workbench let an operator do technical work without the illustrated world. All views share resource identifiers, authorization, operations and evidence. [Field guide](https://packboat-field-guide.sfmskywalker.chatgpt.site/) · [Earlier milestone and decision history](https://github.com/valence-works/packboat/issues/15)

## Journeys

- **Compose an application.** Draw the services of an application and their connections on a canvas, or describe them in a file. Services come from NuGet packages or existing images. The canvas shows and edits the same description.
- **Build or bring an application.** Resolve package and shell inputs, review a manifest, build, verify and publish an immutable image. An existing compatible OCI image can enter through its authorized registry regardless of the application architecture.
- **Run it in every environment.** Setting and secret names are the same everywhere. Values belong to an environment, and secrets come from that environment's own vault.
- **See smoke before fire.** Show which service or application is degraded or down.
- **Operate what is running.** Select an image or a Berth, review the target and inputs, then approve an operation. Retain its identity across changes of view, reconnects and failures. Show which facts came from configuration, the operation journal and the provider, including unknown or stale readings.
- **Understand a connected system.** Follow a logical service across organization-owned environments. Inspect its configured dependencies, consumers and individual deployments. Changing a layout is personal presentation. Copying data, changing a binding or creating a provider resource requires its own explicit intent.
- **Compose where supported.** Standalone capabilities can be shared by independent applications that meet the same host contract. Elsa is one consumer. Aster models resources. Packboat builds and operates artifacts. A business portal owns its customer behavior and configuration. Sharing a foundation preserves independent releases, permissions, persistence and optional UI.

## Product boundaries

A package supplies implementation. A configured bundle selects capabilities and settings. A logical Application Blueprint describes application structure or behavior. An OCI image packages runnable bytes. A Deployment Blueprint proposes changes to concrete resources and bindings. The delivered publication Blueprint traces immutable build provenance. These artifacts have different owners, identities and lifecycles. [Blueprint walkthrough](../discovery/logical-blueprint.md) · [Composition decision](decisions/0001-independent-hosts.md)

The approved handcrafted design applies across navigation, inspectors, catalogs and empty states. Use keyboard-accessible controls and textual operational states. A new menu and a canvas-first composer are [approved and being built](roadmap.md#order-of-work). Changes to the visual direction return to the owner with screenshots of the implementation. Rendering, animations and optional clients remain outside the execution contract. Additional artifact formats and commercial packaging need their own evidence and decisions. [Approved implementation gallery](../reviews/handcrafted-portal/README.md)
