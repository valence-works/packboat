# Packboat roadmap

The owner approved this order on 25 December 2026. It replaces the [Connected Harbor roadmap](https://github.com/valence-works/packboat/blob/996d60a4b6b496021fd7582ce5366fad64a3a7c3/docs/product/roadmap.md) of 2 December. The [checkpoint](checkpoint.md) shows what is already on `main`.

**Goal:** make DevOps simple. You compose an application, deploy it to your own cloud, and manage it from the same place. The first real application, an Orchard Core site with a few blog posts, has run on Azure since 25 December 2026.

## Order of work

| | Work | Status | Done when |
| --- | --- | --- | --- |
| 1 | **Deploy to Azure.** Run a composed application, with its PostgreSQL database, on Azure Container Apps. | Done, tested in a real subscription | Several connected services and their database can be deployed, updated, rolled back and removed in a real Azure subscription. A service can keep files, which Orchard Core needs. |
| 2 | **Settings per environment.** Use the same setting and secret names everywhere, with values and secrets that belong to each environment. Describe the application in a file as well as on the canvas. | Works: values, copies and size per environment, their use on Azure, and the [application file](../application-file.md). [Decision 0019](decisions/0019-environment-values.md) | One saved version runs in two environments with different values, and no secret value is stored in the version. |
| 3 | **Packboat's own backup and restore.** Packboat will hold access to a cloud account and the history of every application. | Done on 26 December 2026, part of [Packboat on one server](decisions/0023-one-server.md) | A lost Packboat installation is restored from a backup, and it can still manage the applications it deployed. The limits of rolling back data are written down. |
| 4 | **First real application live on Azure.** An Orchard Core site that the owner hosts. | Done on 25 December 2026. It ran before step 3, so the Packboat that manages the site has no backup yet | Packboat deployed the site and has updated it and rolled it back once. The blog posts and uploaded files are still there. Azure's own address is enough. A custom domain name can follow. |
| 5 | **Smoke on the canvas.** Show which service is degraded or down, and which version it started after. | Done on 26 December 2026. The checks and the rule for the e-mail ran in a real subscription, the canvas against a simulated Azure. The lists and the canvas show the real status of applications in Azure, with failed requests, the database server and a way back to the version before. Azure can send an e-mail when a site is down, but nobody has received a real one yet. [Decision 0024](decisions/0024-application-health.md) | A failing service in a running application shows up on the canvas without opening the Azure portal. |

Each step ships as small pull requests. A later step can be designed while an earlier one is being built.

**After step 4, in this order:**

- **Packboat on one server.** Done on 26 December 2026, together with step 3. [What was proven](checkpoint.md#packboat-on-one-server) · [Decision 0023](decisions/0023-one-server.md). A simple installation for a team that runs its own Packboat. Someone installs it on one Linux server from one page, signs in with their own account, builds an image, deploys it to an Azure environment, and updates Packboat without losing data. A second server restored from the backup can then deploy a new version of the same application.
- **A public API and a .NET SDK.** Done on 30 December 2026, with [two runs on empty servers](checkpoint.md#the-public-api--step-8-of-8). [Approved design](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q). Packboat works completely without its portal and without Keycloak. It was built in eight steps: [permissions](decisions/0025-permissions.md), [keys](decisions/0026-api-keys.md) and reading, applications, builds with the [.NET client](decisions/0027-api-client.md), [other sign-in services](decisions/0028-sign-in.md), [infrastructure](decisions/0029-infrastructure.md), [access](decisions/0030-access.md), and [the portal on the same API](decisions/0032-portal-uses-the-api.md). Done when a script takes an empty server without portal and Keycloak to an application running in Azure, and a second script does the same with Microsoft Entra as the sign-in service.
- **Templates as files.** Done on 29 December 2026, with [a run in Azure](checkpoint.md#templates-as-files--step-1-of-3). [Approved design](https://claude.ai/artifact/X7jiMCFbQG6xw7rKvPNWu5) · [Decision 0033](decisions/0033-templates.md). First templates as application files that you save, download, upload and answer questions for. Then passwords that Packboat makes, own names for database settings, start commands and more registries, with templates for more services. Then adding a template to a design that is already open, which replaced the service gallery. Done when somebody saves an application as a template on their own computer, uploads the file to another Packboat, answers its questions and has a working site in Azure.

**The new menu and canvas** are approved and on `main`: the menu, the service icons and canvas, and the Deploy and Operate screens. Both build on [PR 129](https://github.com/valence-works/packboat/pull/129), merged on 25 December, which saves versions without the local runner.

**Between the steps**, when it fits:

- Rename Nuplane to Packboat in the code. This gets harder with every feature. New installations already use Packboat for what they store outside the code. Whether and when to do the rest is still open. Identifiers of existing Azure installations [must keep working](../../deploy/azure/README.md).

## Frozen until 25 December 2026

The first real application on Azure ended this freeze. Ask the owner before resuming one of these areas, because the steps above come first.

| Area | What exists today |
| --- | --- |
| Kubernetes | The [local pilot](../reviews/application-composer/kubernetes.md) and its [managed mode](../reviews/application-composer/managed-kubernetes.md) |
| Business map | The map and its [layered view](../guide.md#work-from-projects-and-environments) |

Their code stays, its tests keep running, and bugs and security problems get fixed. The canvas has its own approved list of services to drag in.

## Later

- **Export an application to an Aspire project, then import one.** This follows step 4. Packboat stays the owner of the design, so both are one-off copies.
- **Your own Linux server.** Extending the [current pilot](../reviews/application-composer/bring-your-own-server.md) is on hold. Azure Container Apps needs no agent, and a plain server does.
- **Shipyard as a separate package.** The code that creates infrastructure stays in Packboat. The owner chose the API above instead, on 25 December 2026.
- **Other clouds.** AWS, Google Cloud, Hetzner and on-premise come after Azure. The owner decides when.
- **A public gallery of templates**, and a way for vendors to offer theirs. The owner decides when, once other people use Packboat.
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
- [#64](https://github.com/valence-works/packboat/issues/64) designs the operations screens. The approved menu and canvas come first, and ask the owner before resuming its map part.
- [#67](https://github.com/valence-works/packboat/issues/67) adds architecture views to the business map, so ask the owner before starting it.

Check with the owner before starting any other issue from that milestone.
