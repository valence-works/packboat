# Packboat roadmap

The owner approved this order on 25 December 2026. It replaces the [Connected Harbor roadmap](https://github.com/valence-works/packboat/blob/996d60a4b6b496021fd7582ce5366fad64a3a7c3/docs/product/roadmap.md) of 2 December. The [checkpoint](checkpoint.md) shows what is already on `main`.

**Goal:** make DevOps simple. You compose an application, deploy it to your own cloud, and manage it from the same place. The next proof is one real application running on Azure: an Orchard Core site with a few blog posts.

## Order of work

| | Work | Status | Done when |
| --- | --- | --- | --- |
| 1 | **Deploy to Azure.** Run a composed application, with its PostgreSQL database, on Azure Container Apps. | Built and tested in a real subscription | Several connected services and their database can be deployed, updated, rolled back and removed in a real Azure subscription. A service can keep files, which Orchard Core needs. |
| 2 | **Settings per environment.** Use the same setting and secret names everywhere, with values and secrets that belong to each environment. Describe the application in a file as well as on the canvas. | Works: values, copies and size per environment, their use on Azure, and the [application file](../application-file.md). [Decision 0019](decisions/0019-environment-values.md) | One saved version runs in two environments with different values, and no secret value is stored in the version. |
| 3 | **Packboat's own backup and restore.** Packboat will hold access to a cloud account and the history of every application. | Design approved, part of [Packboat on one server](decisions/0023-one-server.md) | A lost Packboat installation is restored from a backup, and it can still manage the applications it deployed. The limits of rolling back data are written down. |
| 4 | **First real application live on Azure.** An Orchard Core site that the owner hosts. | The site is online since 25 December 2026. Its update and rollback are next. It runs before step 3, so its Packboat has no backup yet | Packboat deployed the site and has updated it and rolled it back once. The blog posts and uploaded files are still there. Azure's own address is enough. A custom domain name can follow. The freeze ends earlier, as soon as the site is live. |
| 5 | **Smoke on the canvas.** Show which service is degraded or down, and which version it started after. | Not started, needs a design | A failing service in a running application shows up on the canvas without opening the Azure portal. |

Each step ships as small pull requests. A later step can be designed while an earlier one is being built.

**After step 4, in this order:**

- **Packboat on one server.** Being built since 25 December 2026, together with step 3. [Decision 0023](decisions/0023-one-server.md). A simple installation for a team that runs its own Packboat. It is done when someone installs it on one Linux server from one page, signs in with their own account, builds an image, deploys it to an Azure environment, and updates Packboat without losing data. A second server restored from the backup can then deploy a new version of the same application.
- **A public API and a .NET SDK,** so that another application can do everything the portal can.

Whether these come before or after step 5 is still open.

**The new menu and canvas** are approved and are being built alongside step 1, in three pull requests: the menu, the service icons and canvas, then the Deploy and Operate screens. Both build on [PR 129](https://github.com/valence-works/packboat/pull/129), merged on 25 December, which saves versions without the local runner.

**Between the steps**, when it fits:

- Rename Nuplane to Packboat in the code. This gets harder with every feature. New installations already use Packboat for what they store outside the code. Whether and when to do the rest is still open. Identifiers of existing Azure installations [must keep working](../../deploy/azure/README.md).

## Frozen until the first real application runs on Azure

| Frozen | What exists today |
| --- | --- |
| Kubernetes | The [local pilot](../reviews/application-composer/kubernetes.md) and its [managed mode](../reviews/application-composer/managed-kubernetes.md) |
| Business map | The map and its [layered view](../guide.md#work-from-projects-and-environments) |
| Template gallery | Marketplace templates and the [service gallery](../reviews/application-composer/service-gallery.md) |

Frozen means no new features and no new design work. The code stays, its tests keep running, and bugs and security problems still get fixed. The new menu may move these screens, and the canvas has its own approved list of services to drag in. Orchard Core has a [Marketplace template](../orchard-core-template.md) for local Docker. Running it on Azure is step 4, so the freeze does not block it.

The freeze ends when the site is live, with no trial period. Step 5 is still next. Ask the owner before resuming a frozen area.

## Later

- **Export an application to an Aspire project, then import one.** This follows step 4. Packboat stays the owner of the design, so both are one-off copies.
- **Your own Linux server.** Extending the [current pilot](../reviews/application-composer/bring-your-own-server.md) is on hold. Azure Container Apps needs no agent, and a plain server does.
- **Shipyard as a separate package.** The code that creates infrastructure stays in Packboat. The owner chose the API above instead, on 25 December 2026.
- **Other clouds.** AWS, Google Cloud, Hetzner and on-premise come after Azure. The owner decides when.
- **Parked ideas.** Preview environments, events, more artifact types, AI summaries and the optional rendered client from the old roadmap are not scheduled.

## Needed from the owner

Nothing at the moment. The Azure resource group for testing, and the identity limited to it, are in place since 25 December 2026.

## Choices behind this order

- **Azure comes first** because the owner's own products run there.
- **Pulumi creates infrastructure and never runs applications.** Packboat rolls out images and rolls them back, so an infrastructure change cannot undo an image update.
- **Aspire describes, Packboat runs.** Packboat keeps its own saved format and uses Aspire's names for connection settings.
- **Packboat does not become a monitoring product.** It shows what Azure Monitor or OpenTelemetry already collects.

## Older issues

Open issues from the Connected Harbor milestone are not scheduled unless this page names them. These overlap with it:

- [#55](https://github.com/valence-works/packboat/issues/55) is split. Promotion and comparing settings belong to step 2. Backup, restore and rollback limits belong to step 3.
- [#75](https://github.com/valence-works/packboat/issues/75), [#77](https://github.com/valence-works/packboat/issues/77) and [#78](https://github.com/valence-works/packboat/issues/78) cover settings and shared connections. Use them as input for step 2. They are not scheduled separately.
- [#64](https://github.com/valence-works/packboat/issues/64) designs the operations screens. The approved menu and canvas come first, and its map part is frozen.
- [#67](https://github.com/valence-works/packboat/issues/67) adds architecture views to the business map, so it is frozen.

Check with the owner before starting any other issue from that milestone.
