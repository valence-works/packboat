# Implementation checkpoint

Everything on this page is on `main`. Unless a section says otherwise, it merged in [PR 125](https://github.com/valence-works/packboat/pull/125) on 25 December 2026. "Local revision" and "local branch" name the commit that was tested before the merge.

The [roadmap](roadmap.md) decides what comes next. A next step named in a section below belongs to that pilot and is not scheduled unless the roadmap says so.

Keep only the current work here. When a delivery is no longer current, move its section to the top of the [delivery history](history.md).

## Deploying inside the designer · step 4 of 4

**Deploy…** opens a panel beside the design instead of another page. It fills in the environment where the application already runs, and each block says what happens to it. Cancel returns to the same unsaved design, and nothing is saved until somebody continues. The Deploy tab and the separate Azure form are gone. [Design, states and limits](../reviews/deploy-in-the-designer/README.md)

While it deploys to Azure, people stay in the design. The panel shows the phase and a clock, and each block shows its own step and how long that takes. With the panel closed, a button above the design says how it goes. When a service fails, **Fix** opens it in the design. Operate shows the same progress.

A drawer below the design shows live output for each service: what Packboat does, what Azure reports and what the program prints. It opens by itself when a service fails. Only people who may deploy see it, and Packboat keeps it for the last deployment only. It was read from a real subscription on 30 December 2026, with good and failing versions. Then its defects were fixed, and the same versions ran again. The newest lines, about a service that isn’t healthy yet, came after that and were only tested with a simulated Azure.

Operate has a new panel: what the environment is, one status, the last seven days, a switch for the e-mail, and a list of versions with **Roll back** on the one that ran before. The output of the last deployment is there too.

A new version has to keep running before it goes live: 10 seconds after it answers its check, or 30 seconds when it has no port. Before, a worker that kept crashing went live. [Decision 0021](decisions/0021-azure-rollout.md)

Next: repeat the run in Azure with these fixes. After that this section moves to the history.

The owner then deployed Orchard Core without its database, to see what happens. The program ran but never became healthy, and the panel only said **Starting**. Packboat now refuses that design before it deploys, and the panel says what a failing check answers. When an environment has no PostgreSQL server, the refusal links to the page where an owner adds one. This was tested with a simulated Azure.

## Templates in an open design · step 3 of 3

**+ Add template** next to the canvas puts the services of a template in the design that somebody has open. New names never clash, and a template can use a PostgreSQL server that is already in the design. [Decision 0033](decisions/0033-templates.md#in-a-design-that-is-open)

`--design-only` adds Grafana three times and a template of the organization once, and saves that as one version: two of the three share a server, each with its own database. It doesn't deploy the result.

The service gallery is gone, because templates do its work without a format of their own. [What stayed](decisions/0033-templates.md#instead-of-the-service-gallery). Its sample, an ASP.NET Core API and a worker with PostgreSQL, RabbitMQ and Redis, is now a [template with made passwords](../../samples/orders/README.md). `--orders-template` uploads it, deploys it to local Docker without asking for a password of the broker or the cache, and places real orders, also after a restart of PostgreSQL and Redis. The earlier check of the same sample on Kubernetes ended with the gallery, because Kubernetes refuses passwords that Packboat makes. No journey runs PostgreSQL in Kubernetes any more. The one with [supplied database accounts](../reviews/application-composer/kubernetes-databases.md) uses MongoDB, and a unit test covers the connection string, which only PostgreSQL has.

## Programs that other people made · step 2 of 3

The four parts of the format are ready. Packboat reads public images from quay.io, ghcr.io and Microsoft wherever it may read Docker Hub. A service can name its own database settings with `into`, or get one `url`, in Azure and in local Docker. It can also have a start command of its own, and share a password that Packboat makes with other services. [The format](../application-file.md#a-program-with-its-own-database-settings) · [Decision 0034](decisions/0034-programs-from-others.md)

`--database-grants` runs a private and a shared database under such names in Docker, for services with their own start command. The same test shows that a made password stays the same after a removal and a restart. Own names, start commands and made passwords also ran in Azure, with the templates below. Nobody tried `$(NAME)` or `$$` in a start command there, so the advice not to write them stays. The `url` has only been checked by the .NET tests, so no program has used one yet.

Packboat now comes with templates for n8n, Grafana, Keycloak, Redis and RabbitMQ too. `--built-in-templates` deploys the ones for a single program to local Docker with their real images, and signs in to each. It pulls gigabytes, so it doesn't run in CI. Run it after changing a version: `PACKBOAT_TEMPLATES=redis,n8n` picks some. Keycloak ran with the same image from Docker Hub instead of quay.io.

On 29 December 2026 all five ran in a real subscription, in one temporary environment that was deleted afterwards:

| Template | First deployment | What was seen |
| --- | --- | --- |
| Redis | 1 minute | Accepts connections with all its modules. No public address. |
| RabbitMQ | 1 minute | Started completely. No public address. |
| Grafana | 3 min 15 s | Uses its database, knows its public address and refuses visitors who aren't signed in. |
| n8n | 3 min 15 s | Uses its database and offers to make the owner account. |
| Keycloak | 3 min 20 s | Its sign-in page and admin console open. The image came from quay.io. |

None of them restarted. Nobody signed in there, and no other application used Redis or RabbitMQ. Azure passes on an `X-Forwarded-Host` that a visitor makes up, and Keycloak believes it until `KC_HOSTNAME` is filled in.

Since then Packboat fills that in itself. A service can name a setting under `address`, and in Azure it gets the public address before it starts for the first time, unless somebody filled in another one. The three templates that need it use this. It is tested with a simulated Azure, and Grafana was started with such an address. It hasn't run in real Azure yet. [Decision 0034](decisions/0034-programs-from-others.md#public-address)

## Templates as files · step 1 of 3

A template is an application file that also says what to ask. The API saves, lists, checks and removes templates, and makes an application from one with somebody's answers. The application remembers what the template said, so a deployment still explains each secret. Packboat comes with a template for Orchard Core with PostgreSQL, and one for Elsa with SQLite in local Docker. [The format](../application-file.md#a-file-as-a-template) · [Decision 0033](decisions/0033-templates.md)

The new **Templates** page lists the templates of the organization and of Packboat. It asks the questions, takes and gives files, and copies instructions for an AI that writes one. **Save as template** on an application chooses which settings to ask for. The page replaces the earlier one with two fixed examples. Their own pages still work by address, because placements use them.

The official Elsa images from 3.9 to 3.11.1 only contain SQLite and ignore the setting for PostgreSQL, so Packboat refuses the Elsa template in Azure for now. Its image, settings and folder were tried in Docker: signing in works, also after the container was replaced. The .NET tests cover the file, the rules and the API, and `--design-only` moves a template as a file in the browser.

On 29 December 2026 a blog with Orchard Core 3.0.1 went to a real subscription from an uploaded template file. The deployment took 2 minutes and 17 seconds, and the site had the name that was answered. The run also showed two things that the pages left out, and now say: that a database is being prepared during the first minute, and that files, databases and secrets stay in Azure after a removal.

## The public API · step 8 of 8

Packboat now decides with permissions such as `applications:deploy` instead of roles, with one check for every address. Nobody's rights changed. A test calls every address as every kind of member and compares the answers with a recorded list. [Decision 0025](decisions/0025-permissions.md)

A program can use `/api/v1` with a key. `sudo packboat key create` makes the first one, and that key can make others. A key can be limited to some projects and environments. The API shows applications, their versions and how they run, environments and projects, each by a short name.

A program can also save an application from its file, fill in values for an environment, deploy, roll back and remove, and follow that. It can also upload a package, and with a second request build and publish an image with it. The .NET client `ValenceWorks.Packboat.Client` does all of this from C#, and there is [an example for GitHub](../../samples/github-pipeline/README.md). The client is [on nuget.org](https://www.nuget.org/packages/ValenceWorks.Packboat.Client) since release 0.2.0. People can sign in with any OpenID Connect provider, or Packboat runs without its website and without Keycloak, also on one server. It can also connect Azure, create environments and registries there, add registries and package feeds, and set up projects. Members, invitations, roles, groups at the provider and organizations work through the API too, so an administrator needs no website. The portal sends its own changes through the same API, except the drafts and reviews on the way to a new version or image. [Decision 0032](decisions/0032-portal-uses-the-api.md). [Who may do what](../access.md). [Signing in](../sign-in.md) · [Decision 0028](decisions/0028-sign-in.md) · [How to use the API](../public-api.md) · [Decision 0026](decisions/0026-api-keys.md) · [Decision 0027](decisions/0027-api-client.md) · [Decision 0029](decisions/0029-infrastructure.md) · [Decision 0030](decisions/0030-access.md)

The .NET tests use the real portal with simulated images, a simulated Azure and a simulated Key Vault. The vertical slice runs the example against the real portal, worker and runner, up to the deployment.

On 29 December 2026 release 0.2.0 was tried on two new Azure VMs, with [one script](../../samples/headless/README.md) that starts on an empty server:

| Step | Result |
| --- | --- |
| Empty server, without a website and without Keycloak | 8 minutes until the application answered in Azure: 2 for Docker and Packboat, 1 for the registry, 2.5 for the environment, 1.5 for the image and 1 for the deployment. |
| A new version with the [pipeline example](../../samples/github-pipeline/README.md) and the client from nuget.org, on another computer | 144 seconds. None of the 168 visits during it failed. Its limited key got a 403 for members and for creating an environment. |
| Another empty server, with Microsoft Entra as the provider | The same script, also in 8 minutes. The owner opened the link of the installation the next day and signed in with a Microsoft account. |

In both runs the example answered at `/demo/hello`, so **Open app** in the portal led to a 404. Since then the example answers at the root, and Open app goes to the [`path`](../application-file.md) of a service in Azure too, as it already did in local Docker. The API shows that address as `firstPage`. This is tested with a simulated Azure. The changed script hasn't run on a new server yet.

Not tried: the workflow file of the example in GitHub itself, groups from Entra, a work account in Entra, and another provider such as Auth0.

## The real status of applications in Azure · step 4 of 4

The worker checks every application in Azure once a minute: its copies, their restarts, the public address, the requests that failed and the database server. **Applications**, **Environments** and **Operate** show Ready, Degraded, Down or Unknown instead of "Deployed". Operate draws the application as it was designed, with smoke or fire on the service that has the problem, the reason, since when and after which version, and the problems of the last 30 days. It has Roll back, Remove and Deploy, so the separate page with applications in Azure is gone. [Decision 0024](decisions/0024-application-health.md)

The .NET tests cover the rules, the timing, the history and several workers. `--azure-environment` breaks and repairs services in the browser, for an owner and for somebody who may not deploy. `ApplicationMailServiceTests.cs` and `AzureMailTests.cs` cover the e-mail that Azure sends when a public address is down, which is off until somebody turns it on. The worker's own check and the rule for the e-mail also ran against a real environment in Azure. Nobody received a real e-mail yet.

## One menu on the left

The header and the row of pages below it became one vertical menu, approved by the owner on 25 December 2026. Applications, Build, Environments and Settings each list their pages; an opened service lists its own under Build. The menu can shrink to icons that show their pages on hover or focus, which this browser remembers, and it opens from a button on narrow screens. It replaces the four areas in the header. [Design and evidence](../reviews/vertical-menu/README.md)

## A composer that uses the whole window

After the owner's review of the dashboard on 25 December 2026. On a wide screen the canvas fills the width and ends with the window; the list of services and the details scroll on their own. A variable takes two lines instead of a block, with icon switches for a secret and for a value per environment. The name, the version and the actions share one row.

Some public images can't use every database. `KnownImages` lists what Packboat knows, with Orchard Core as the first entry. The canvas refuses such a connection, and saving or reviewing a version checks it again. An image that isn't listed is never refused.

Environments → Databases now talks about database servers, because Packboat has no other kind of resource. The business map shows links to other pages as links instead of tabs. **Packages** leads to the package feeds and the build plan.

The .NET tests cover the database check. `--design-only` covers the height of the canvas and a refused database, and the composer journeys cover the rest.

## Packboat on one server

Packboat now runs in production mode outside Azure. The runner then only plans and builds images, the worker publishes to every registry that Packboat supports, and the programs reach each other by container name inside the server. A new installation can use Packboat instead of Nuplane in registry paths, Azure access rules and Pulumi state. Existing installations keep their names. [Decision 0023](decisions/0023-one-server.md)

The `packboat` command installs it: `install`, `status`, `user add`, `user reset`, `address`, `backup`, `restore`, `azure connect` and `update`. It makes an encrypted backup elsewhere every hour, and Settings warns when that stops. An update that doesn't start is undone by itself. Signing in needs a password and an authenticator app. A login limited to one resource group lets it work in Azure, and an environment gets pull access to the registries there by itself. [Installing](../one-server.md)

A workflow installs Packboat with the real command for every pull request, signs in with an authenticator app, builds an image, adds a person, moves to another name, deletes the installation and restores it from the backup. It also undoes an update that fails and finishes one that was interrupted.

Releases are [on GitHub](https://github.com/valence-works/packboat/releases), and their images are public. On 26 December 2026 this was proven on new Azure VMs, by following the page:

| Step | Result |
| --- | --- |
| Install 0.1.0 | 2.5 minutes, including the first backup to Azure Blob Storage. The certificate came from Let's Encrypt. |
| Connect Azure, make a registry and an environment, build and publish an image | Worked. The registry took 1.5 minutes, the environment 4, the image 1.3. |
| Update to 0.1.1 and to 0.1.2 | 78 and 76 seconds. The website was away for about 25 seconds, and everything was kept. |
| Deploy the image to Azure | 73 seconds, after a fix. Release 0.1.0 refused every image, because outside a development machine no registry was allowed as a source. |
| Delete the server, restore on another one with only the recovery sheet | The restore took about 140 seconds. Accounts, projects, history, the registry and the environment were the same. |
| Deploy a new version from the restored server | 80 seconds. The application answered all 237 visits between the deletion and this version. |

Not tried on a real server: S3 and SFTP storage from a real provider, Tailscale, and an update that fails. The workflow covers the last one.

## Third-party licenses in the published images

Each image now carries the licenses of the software in it. `/app/THIRD-PARTY-NOTICES.txt` covers the .NET and web packages, and `/usr/share/doc` covers Pulumi, its plugins, Docker and Buildx with the open source code inside them. A Microsoft library that may not be redistributed is no longer part of the programs. The .NET tests refuse a package with a license that nobody checked. `packboat licenses` shows those of the command.

## The application file

A saved application can be read and edited as YAML. **Canvas | Code** in the composer switches between the two views of one design, with download and upload. Mistakes are named with their line, tags become exact images, and a conflict shows the difference with the newest version. **Environment values → Edit as file** does the same for the values, copies and size of one environment. [Format](../application-file.md) · [Decision 0019](decisions/0019-environment-values.md#the-file)

The .NET tests cover the format in both directions and the mistakes. `--design-only` writes, saves, downloads, uploads and merges a file in the browser, also on a phone width. Not in the file yet: the public service.

## Copies and size per environment

**Applications → Environment values** now also sets how many copies of each service run in Azure and how large they are. Production can run three copies of a service while Staging runs one, from the same saved version. The review shows the total that Azure charges for, visitors move only when every copy is ready, and a rollback restores the earlier numbers. A service that keeps files stays at one copy. [Decision 0019](decisions/0019-environment-values.md#copies-and-size)

The .NET tests cover the limits, older saved settings and releases, and a rollout where only some copies start. `--design-only` covers the screen and `--azure-environment` covers the review and the release that the worker gets. On 25 December 2026 `AzureApplicationProof` ran a service with two copies in a real subscription through an update, a refused version and a rollback. Both copies were ready before each switch, and none of 1283 visits failed.

## Orchard Core on Azure · step 4 of 4

A database connection can also fill one setting with the complete connection string, for programs such as Orchard Core that read nothing else. Packboat writes it to the Key Vault next to the password, and it works the same on local Docker and Kubernetes. Setting names may have 128 characters. The [guide](../orchard-core-azure.md) has every setting for a blog. `--design-only`, `--orders-template` and `--azure-environment` cover it in the browser.

On 25 December 2026 Packboat created an environment in a real subscription in under 9 minutes and put Orchard Core 3.0.0 online in about 2, with its own database and a kept folder. Three posts and an uploaded picture survived an update to 3.0.1 (77 seconds), a rollback (67 seconds), a second update and a restart. None of 743 visits during the first update and the rollback failed. **Environments** names the applications that run in Azure, with their version and status.

## Databases and files in Azure · step 3 of 4

An environment in Azure can have a private PostgreSQL server, chosen when it is created or added later without touching what exists. Each service that needs PostgreSQL gets its own database and login, prepared before the new version starts. A service can keep files in its own file share; it then runs as one copy, and Packboat takes a snapshot before every update. A rollback changes the version, never the data. Removing an application keeps its databases, files and secrets. [Decision 0022](decisions/0022-azure-postgresql.md)

The .NET tests run this against a simulated Azure, and `--azure-environment` covers it in the browser. On 25 December 2026 a real subscription got a server in an existing environment and ran four connected services with a database and files. None of 1280 requests during the updates and the rollback failed.

## Applications in Azure · step 2 of 4

[PR 140](https://github.com/valence-works/packboat/pull/140). In **Deploy**, an Azure environment is one of the places a saved version can run. The review shows what changes per service, the public address and the secrets that are missing. All new services must be healthy before visitors move to them. When one isn't, the page names it with the reason and the old version keeps serving. The owner can update, roll back and remove. It uses the values of that environment. [Decision 0021](decisions/0021-azure-rollout.md)

The .NET tests run the rollout against a simulated Container Apps service, and `--azure-environment` runs the journey in the browser. On 25 December 2026 a real subscription deployed three connected services, updated them, refused a broken version, rolled back and removed them. None of 1217 requests during the updates and the rollback failed. The .NET tests also stop the worker during the switch and then break the new version: visitors get the previous one back before the new one stops. That case has not been run in a real subscription.

## Azure environments · step 1 of 4 for composed applications on Azure

An organization owner can create an environment in Azure from **Environments → Create in Azure**. Pulumi shows what it will create, the owner approves that plan, and Packboat records the environment under its name. A failed attempt can be repeated and continues with what exists. The card of the environment shows its address and what it offers; a list above the cards holds only plans to approve, work in progress and failures. [Decision 0020](decisions/0020-azure-environments.md) records who owns what.

The .NET tests run the real Pulumi program against a simulated Azure. `npm --prefix src/Web run test:e2e -- Sqlite --azure-environment` runs the owner's journey. On 25 December 2026 an environment was created in a real subscription, stopped halfway and finished, and a second run changed nothing. Azure bills a load balancer and a public IP address for it.

## Values per environment

Merged in [PR 133](https://github.com/valence-works/packboat/pull/133).

A saved application can have settings without a default. **Environment values** in an application fills them in per environment, compares environments and shows what is missing. Values have their own versions. A local deployment to a named environment uses them, shows each value with its origin in the review, and records the version it used. A deployment without a needed value is refused. [Decision 0019](decisions/0019-environment-values.md)

`npm --prefix src/Web run test:e2e -- Sqlite --design-only` covers composing, editing, conflicts and the phone layout. The `--docker-environments` journey deploys the values of Staging and refuses Production. Not covered: SQL Server for these journeys.

## Deploy and Operate

Deploying has since moved [into the designer](../reviews/deploy-in-the-designer/README.md).

**Applications** is now one list of designs with the places they run. Inside an application, Design, Deploy and Operate are views of the same thing. **Deploy…** saves a changed design first, then asks where it should run. Running applications open on the same canvas, with status, address and versions beside it. This replaces the three separate task pages. No stored data changed. A Kubernetes target that can't be reached is now listed as disabled instead of left out, so its applications aren't reported as not running.

Deploying another version still creates a second copy. Only Azure replaces a running version in place. The Kubernetes journeys were updated but not run. [Design, evidence and limits](../reviews/deploy-and-operate/README.md)

## Application canvas

**New application** opens on the canvas. A list on the left holds services built here, apps, databases and message brokers. Select or drag one to add it, drag a block's handle to connect it, and move blocks freely. The inspector opens only for the selected service and keeps image details under **Advanced**. Each kind of service has its own icon. Removing a service can be undone.

Positions are saved beside the version in `ApplicationVersions.Layout`, keyed by service name. They are not part of the version's document, so moving a block changes neither the version nor a deployment. On a local development registry, images published from **Build** are now an authorized source (`built`), so they can be composed and deployed without a grant. [Design, evidence and limits](../reviews/application-canvas/README.md)

## Composing without a local runner

A workspace without a local runner can now compose an application, inspect images, describe them in the image catalog, and save, reopen and revise versions. Before this, **Applications** showed only "Local Docker is unavailable", so a hosted workspace with a paired Linux server had no way to create a version for it. **Deploy** and **Operate** point to the web server when that feature is on and otherwise say that no target is connected. What needs the runner is left out: **Deployments** isn't in the menu, and **Build** offers no local runtime. An old link to such a page says why it is empty and leads to **Applications**.

**Databases** lists the PostgreSQL server of every environment in Azure, and which application uses which database there. It shows what Packboat deployed and doesn't ask the server itself, so a database that no running version uses isn't listed. Creating, sharing or removing a database there isn't built.

Without a target, inspection reads the registry from the portal. It prefers the paired server's platform, then accepts an AMD64 or ARM64 Linux build. A version pins the source manifest as before. The browser receives variable names, ports and volume paths, never image environment values. Reviewing and deploying to local Docker still require the runner.

`npm --prefix src/Web run test:e2e -- Sqlite --design-only` exercises this signed in, with the runner unconfigured, at desktop and phone widths. The registry needs an organization grant (`Oci:Sources`) or `Oci:PublicDockerHub`, managed databases appear in Design only with Docker Hub access, and the image catalog needs `Composer:Directory`. The Linux server still accepts one stateless HTTP service per version. Composed applications with several services will run on Azure Container Apps first.

This merged in [PR 129](https://github.com/valence-works/packboat/pull/129).

## Applications journeys in CI

Merged in [PR 128](https://github.com/valence-works/packboat/pull/128) on 25 December 2026.

The [Applications workflow](../../.github/workflows/applications.yml) runs the signed-in journeys that need only local Docker on every pull request and on `main`, using SQLite. Enabling them exposed two outdated tests. The combined rollout now opens the missing secret after choosing an environment, and the image catalog keeps the diagram in view while dragging. Product behavior is unchanged. SQL Server, Kubernetes and the Linux server journeys still run manually.

## Bring your own server · dedicated Linux pilot

Local revision `4d2c078` on `codex/packboat-consolidation` follows `1c01488`. **Environments → Web server** pairs an operator-owned Docker host using an outbound agent. **Applications → Web server** reviews a saved single-service version for an HTTPS subdomain. One workspace can use one server, one DNS zone and one operator-approved image repository or namespace. Docker and Caddy serve the sites independently of Packboat.

The [operator guide and signed-in checks](../reviews/application-composer/bring-your-own-server.md) and [local receipt](../reviews/application-composer/server-result.json) cover two HTTPS apps, enrollment, review invalidation, secrets, failed updates, rollback, offline serving, restart, reconnect and selective removal. Public DNS and certificates, private registry pulls on the host and customer applications still require an explicitly approved live pilot. The next step is a read-only review of the proposed host, image requirements, network and rollback plan with the operator. No remote host access, publication, staging or release change.

## Web application hosting · local Docker pilot

On local branch `codex/packboat-consolidation`, product commit `fdbd438` follows `e056afe`. In **Applications → Operate**, deployment managers can give independent applications HTTPS subdomains on one loopback listener. They can review a switch to an already running replacement, roll back, release the previous deployment and disconnect. Other services stay off the gateway.

The [walkthrough and signed-in checks](../reviews/application-composer/web-hosting.md) cover real TLS on macOS, two applications, a failed replacement, stale review, restart, rollback and independent removal. [Image digests and results](../reviews/application-composer/web-result.json) accompany the screenshots. The separate Docker Orders journey also passed. This is a local pilot with a private issuer. Public domains, remote server onboarding, Kubernetes ingress and staging remain outside this check. No issue, PR or release was created.

## Application inputs and task navigation · local pilot

[Walkthrough, screenshots and verification](../reviews/application-composer/metadata.md). Local product commit `368f8ef` combines the application pilot with the Rivetline runner and CShells profile work from `e660185`. Applications now groups the first actions under Design, Deploy and Operate. The ACS importer and independent image catalog use the same input summary. The selected requirements file and each image description keep their own identity. Owners can describe typed settings on an existing image, reset overrides and supply secrets at deployment.

The signed-in SQLite checks exercised the shared PostgreSQL import in two isolated Docker environments, a manual and described relay, MongoDB and two MQTT providers. The split assignment was inspected in the browser and reconfigured with the headless pilot. Harbor Supply ran from one version on Docker and disposable Kubernetes. The ACS path still uses authorized placements and the existing pilot adapter. The canvas remains the entry point for authoring reusable image compositions. No cloud rollout or release is included.
