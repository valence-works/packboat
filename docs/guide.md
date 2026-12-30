# Using Packboat

What you can do in the portal, task by task. To start Packboat on your own machine, see [Run locally](../README.md#run-locally).

The optional [Elsa Core + Scheduling preset pilot](reviews/preset-authoring/README.md) needs its Keelchart inputs installed before you start the local runner. Open **Build → hello-host → Build plan** to use it. Package-based builds remain available.

## Start with an application

Open **Applications → Deploy an image**. Choose an authorized registry, type an image such as `nginx:alpine`, then **Inspect**. For this example choose **Local HTTP**, container port **80** and readiness path **/**. Review the resolved digest and select **Deploy application**. Open the running app or use **Add services** to grow it on the canvas.

Start with **New application** for a connected deployment. Select or drag services from the list on the left: **Built here** holds the services you published from **Build**, and the other groups hold databases, message brokers and described images. **+ Add image** takes any other image, and **Use existing** a running service. Drag a block's round handle to the service it uses. Packboat fills in the variables it knows and otherwise asks for the environment variable and address format. Drag a block, or press the arrow keys on it, to move it. Moving blocks doesn't create a new version. Review the resulting addresses, startup order, storage and ownership. See [the local walkthrough](reviews/application-composer/README.md) and [the separate Score experiment](../samples/score/README.md).

Use **Environments → Databases** to create a workspace database server. In **New application → Add resource**, connect to that server or create a dedicated one. Packboat gives each connection a separate database and scoped account. [Try the two-application walkthrough](reviews/workspace-resources/README.md) to review impact, change a binding and recover the original data.

Choose **Deploy…** to save the design as a version and continue. Pick where it should run, supply the secrets, volumes and database servers it needs, then review and deploy. [See the Deploy and Operate screens](reviews/deploy-and-operate/README.md).

Mark a setting **Set per environment** when it has no sensible default. Open **Environment values** in the application to fill it in and compare Staging with Production. Prefer text? Choose **Code** to edit the same design as a [YAML file](application-file.md), or to download and upload it.

**Applications** lists every design with the places it runs. Open one to design, deploy or check on it. **Save version** keeps a design without deploying it. **Save new version** leaves running containers unchanged. [See the version walkthrough](reviews/application-composer/versions.md).

Composing and saving versions also work without a local runner, for example on a hosted portal. Controls that need one, such as **Use existing**, are then hidden.

Run that version in separate [named Docker environments](reviews/application-composer/environments.md) by choosing an environment when deploying. A workspace owner can open **Applications → Shared settings** to review a setting across services in that environment. [Recover a stopped rollout](reviews/application-composer/rollout-recovery.md) to see which replacements passed readiness and how another workspace owner can take over.

With the [optional local Kubernetes runner](reviews/application-composer/kubernetes.md), open a saved version without persistent mounts and choose **Deploy…**, then the Kubernetes place, to run the same design in a dedicated namespace. Assign an [existing MongoDB database](reviews/application-composer/kubernetes-databases.md) under **Deployment inputs**. The namespace operator manages access. Local Docker stays available.

## Find your way around

The menu on the left has four areas with their pages below them. **Applications** composes and deploys services. **Build** makes them from NuGet packages, and shows the pages of the service you opened. **Environments** holds the places they run, with databases and the business map. **Settings** holds package feeds, base images, container registries, and people and access. The button beside the logo reduces the menu to icons, which show the pages of an area when you point at them or reach them with the keyboard. In a narrow window **Menu** opens it. Bookmarks to earlier pages keep working.

Open **Build** to choose a service or start a new one. In the code and API a service here is still a *project*. It keeps its build plan, packages, builds, published candidates and releases together. **Build and publish** groups the package, image, publication and local runtime tasks. **Applications → Templates** starts an application from a template. You can also save an application as a template, and take it along to another Packboat as [a file](application-file.md#a-file-as-a-template). Operators without an organization open organization setup.

Open **Environments** to find configured environments, see which applications run in Azure with their version and status, compare service placements in cards or a table, and carry the selected resource into **Business map**. Use the map to follow a project's configured feed and registry or compare a logical service across environments. The inspector distinguishes the recorded deployment from the provider's current observation. Owners can open **Configure environments and services** from the directory or the map. Creating a placement writes the association. Deploying software remains a separate reviewed action. [Map and API contracts](api/connected-system.md) · [Implementation checkpoint](product/checkpoint.md)

In **Business map**, choose **Layered map** to move from environments through configured resources to deployment evidence. **Recorded observations** opens the timestamped connected-service archive. Use **Return to layered map** to resume the same resource selection. With a reviewed HTTP history monitor 2.0.0, the map can show a timestamped observation on the exact monitored relationship. The configured map reports unavailable runtime observations where it has no source. [Layered map and recorded outage screenshots](reviews/layered-environment-map/README.md#signed-in-implementation-evidence)

From an application placement in **Environments** or **Business map**, open its template deployment review. Inspect the destination, exact image digest, storage and probe before confirming. Open the recorded launch from the deployment receipt. [Signed-in desktop and mobile walkthrough](reviews/workbench-placement-deployment/README.md)

In **Build → New service**, start a custom build or use an existing image from a registry or stock template. You can save a service with just a name. Choose **Open build plan**, then select a base image when prompted. Saving service settings returns you to the plan to add packages. After verifying a build, connect an organization registry and review the exact destination before publishing. [First project walkthrough](reviews/project-onboarding/README.md)

Choose **Preview monitoring** in Deployments or in a service's **Releases** to review adding an HTTP monitor to a saved application. Choose the environment and application, then **Preview changes**. Packboat lists the proposed actions in dependency order. The review shows the expected data impact and what still needs verification before deployment. [Change-preview decision](product/decisions/0003-deployment-change-preview.md)

With the local Docker runner, an owner can also choose a running application and its declared HTTP endpoint, then **Review deployment** and **Approve deployment**. If the connection fails after the monitor starts, open **Preview monitoring → Open monitoring deployments** in Deployments. Select the execution to inspect its receipts. Once the reviewed application is running again, the approving owner can choose **Reconcile and resume**. Packboat checks the existing monitor and retained storage before retrying the connection. [Approval and recovery](product/decisions/0004-connected-monitoring.md) · [See the failed and recovered connection](reviews/connected-monitoring/recovery/README.md)

Open **Connected services** in **Releases** or the Business map to inspect a recorded Orchard, PostgreSQL and Uptime Kuma run. Select a service to see its dependencies, retained storage and replacement evidence. Switching views keeps the same run and selection. An owner can save the controlled Docker qualification’s `observation.json` in the **Services** view. Each record identifies where and when the services ran. [Observation contract](product/decisions/0005-connected-service-observations.md) · [See the three staging views](reviews/connected-services/README.md#signed-in-staging-review)

In **Connected services**, select a heartbeat to see what happened at that instant. The incident assessment names the monitored HTTP route, the service expected to run, direct Blog checks when available, and which dependency was affected. The **Services** and **Business map** views preserve the selected heartbeat when you switch views. [Review the Orchard outage on staging](reviews/orchard-severity/README.md#signed-in-staging-review) · [Severity and dependency rules](product/decisions/0006-observed-severity-and-impact.md)

Two sample business portals use Packboat's locked image plans and share one Aster.Core capability. Beacon Dispatch publishes a driver handover directly. Linden Suppliers publishes a checklist through Elsa. Both reopened their own stored publication across independent Azure staging upgrades. [See the running portals, screenshots and reuse measure](reviews/two-business-portals/README.md)

World and Artisan Harbor are archived design studies. Old links now open the corresponding project, environment, publication, deployment receipt or recorded observation. Browser-local island positions and zoom levels are not configured resources. [Original study and screenshots](reviews/handcrafted-portal/README.md)

## From package to running image

| Step | What you do |
| --- | --- |
| **Choose a package** | Upload a `.nupkg` to your organization's image project, or select an exact version from the project's assigned feed. |
| **Review the plan** | Inspect the resolved dependencies, base image, and CShells settings. Download the build inputs to reproduce the plan with the CLI. |
| **Build and verify** | Choose **Build image**. The runner uses the [Rivetline SDK](reviews/rivetline-build/README.md) to assemble the approved profile, then checks startup offline. **Live work** shows queued and executing operations, the current stage, and streaming logs. |
| **Publish and run** | Publish the verified candidate to the registry, then copy its digest-pinned Docker commands. The sample HTTP feature serves `/demo/hello`. |

![Illustrated build workflow from a NuGet package through a reviewed plan and verification to the registry](images/nuplane-workflow.jpg)

The local preview runs this workflow with two sample organizations and a local registry. The Azure pilot uses private Blob Storage and Azure Container Registry, with an isolated Linux runner per Batch job. With an authorized cloud connection, organization owners can preview and approve a new Azure Container Registry and deploy a verified image digest to a connected Azure Container App.

### Review a hosted deployment

For a project with an authorized Azure Container App, select a published candidate and choose **Review hosted deployment**. Review the exact digest, app, container and current revision, then confirm. **Hosted deployment** keeps the operation in its history. Its provider observation shows which revision and image Azure currently serves and links to the app when it has public HTTP ingress. Opening a saved deployment link restores that operation. [Hosted Berth screenshot](reviews/handcrafted-portal/hosted-berth.jpg) · [Azure setup](../deploy/azure/README.md#release-to-staging)

Select **Open Blueprint** on a published image or hosted deployment to see the root package, frozen shell settings, reviewed manifest, verified build and publication together. From the diagram you can reopen the exact source manifest or return to the same candidate or deployment receipt. The sample package declares `GET /hello`; a reviewed shell with path prefix `demo` exposes the declaration as `GET /demo/hello`. Earlier publications retain their build history even when they have no route declarations. [Blueprint walkthrough](discovery/logical-blueprint.md)

### Reuse a setting within a shell

For a compatible host, open **Shell settings JSON** in the build plan. Define a non-sensitive string, number or boolean once in the shell's `Values` and reference it from individual settings.

```json
{
  "CShells": {
    "Shells": {
      "shop": {
        "Values": { "RetryLimit": 3 },
        "Features": {
          "Orders": { "MaxRetries": "$value:RetryLimit" },
          "Inventory": { "MaxRetries": "$value:RetryLimit" }
        }
      }
    }
  }
}
```

Review checks the effective values against the selected packages and preserves the references in the plan. A shell without `Values` treats these strings literally. Final verification depends on the target host and its features. Keep credentials and other runtime inputs out of build settings, including `Values`.

### Launch a published image

Open the project and choose **Build and publish**, then **View images**. Search by package, version, tag, or digest. Select an available digest to see its verified source build and publication details.

Choose **Launch container**. Review the generated name, container port and application path, then choose **Launch**. Docker assigns a loopback host port. Use **Open app** to visit that endpoint and **View container logs** for diagnostics. A running process and a passing health check are reported separately.

An image link carries the exact publication and digest. Refresh or return to the project to inspect the same instance. **Stop container** keeps it in place, **Restart container** starts it again, and **Remove container** asks for confirmation before freeing the slot. The published digest remains available for future launches.

### Recover a previous launch

Open the project’s runtime and choose **History** to inspect the inputs, digest, outcome, and diagnostics for a previous launch. Copy the record link to reopen it. If the runner disconnects, a record already read in this session shows when it was last observed.

For the API, read `GET /api/orgs/{organizationId}/projects/{projectId}/berth/launches` for the latest 20 launch records. Append `/{launchId}` to retrieve a particular launch, including one older than the list. Each record contains the reviewed inputs, image digest, last recorded status and any saved diagnostics. `isLatest` identifies the latest launch for that project. These records remain readable during a Docker outage while the local runner and its journal are available. Open the runtime inspector for a fresh observation.

### Deploy an existing registry image

Open **Container registries → Deploy from Docker Hub** to create a one-service application. To follow the standalone example below, open **Deployments → Advanced standalone deployment**. Select a source, enter the repository and a tag or digest, and name the workload. Public Docker Hub accepts both `mongo` and `library/mongo`. Select no endpoint, loopback HTTP with an application path, or loopback TCP. You can also supply one named volume, environment variables, secrets, a container user and a restart policy. Review the resolved platform digest, target and inputs, then choose **Confirm deployment**. Packboat records external verification as **Unknown**.

For a first run, choose **Use MongoDB example**, set the root password under **Environment variables** and keep the other defaults. After deployment, connect to the displayed TCP address with username `admin`, your password and authentication database `admin`. Docker assigns the host port. Use the same volume name to retain data across replacements. An initialized database keeps its original credentials. See the [local pilot and limits](reviews/docker-hub/README.md).

Public pulls are enabled by default on a local development registry setup without explicit source grants. They come from Docker Hub, quay.io, ghcr.io and mcr.microsoft.com. To override this, set `Oci:PublicDockerHub` on both Portal and Runner. It counts for all four. A source of your own for one of the last three replaces it for that organization. Existing operator allowlists continue to apply by default. This source is independent of publishing destinations. An application can give a service [another start command](application-file.md#another-start-command) where its organization can use all of Docker Hub, quay.io or ghcr.io. Elsewhere it needs `Oci:Commands=true` on both Portal and Runner, and `false` turns it off everywhere. Without a local runner, such as on one server, an application can also use the registries under **Settings**, without a grant.

Each **Service name** creates an independent deployment on the workspace Docker network. Named services share network access. Select **Connect to** to pass a running service’s DNS name in a host environment variable. Use the container’s internal port. No host port is needed for a database used only by other containers. Leave the service name blank for the original standalone deployment. Project deployments and templates keep their existing controls.

Try [Harbor Notes with MongoDB](../samples/harbor-notes/README.md) to save a note, restart either service and check the result. Select either card in **Deployments** to inspect its endpoint, configuration, launch history or controls. Stopping one service leaves its consumers running, though their connections may fail.

For local development, push an image to the development registry under `packboat/external/<organization-id-without-hyphens>/`. The source selector displays the exact allowed namespace. Services published from **Build** to the same registry are available as **Built in Packboat** without a grant. The source key `local` is reserved, and so is `built` while a local development registry is configured. Operators can authorize additional sources by configuring the same `Oci:Sources:<key>` entry on the Portal and Runner with `OrganizationId`, `Registry` and `Namespace`. An optional `RegistryId` references the organization's configured Azure Container Registry credentials. The review resolves a Linux amd64 or arm64 image compatible with the local daemon before accepting the launch.

### Run an application in Azure

An owner first creates an environment under **Environments → Create in Azure**. After that, open an application and choose **Deploy…**. A panel opens beside the design. Pick the environment under **Where should it run?**, unless it is already filled in. The review shows what changes for each service, which service gets the public address, and which secrets still need a value. Packboat sends visitors to the new version only when all its services are healthy and keep running for 10 to 30 seconds. A program that finishes and stops, such as a script, can’t be a service in Azure, because Azure starts it again every time. Meanwhile each block shows its step, and you can close the panel and keep designing. **Output**, below the design, shows what each service prints. If a service fails, the panel says which one and why, and the old version keeps serving. **Roll back** restores the previous version with the settings, secrets, copies and size it had. **Remove** deletes the application from Azure and keeps its secrets and files.

Packboat checks the application every minute. **Applications** and **Environments** show its status, and **Operate** shows which service has a problem: smoke when it is degraded, fire when it is down. Select the service to read why, since when and after which version. [What each status means](product/decisions/0024-application-health.md)

**E-mail me when it is down** in **Operate** lets Azure send an e-mail when the public address of an application stops answering, and another one when it works again. That also works while Packboat is off. Azure sends a code to a new address first, and nothing else until somebody enters it. The e-mail is off until you turn it on, and Azure charges about $4.40 a month for each application. Azure tests every 15 minutes, so the e-mail comes within about 20 minutes.

A service with a folder for stored files keeps them in Azure Files, apart from its versions. Packboat makes a snapshot before every update and rollback. You restore one in the Azure portal, because rolling back a version doesn't bring back older files.

A service that needs PostgreSQL gets its own database when the environment has a PostgreSQL server. An owner chooses that when creating the environment, or later with **Add PostgreSQL** on the card of the environment. Packboat makes the password itself. [How databases work in Azure](product/decisions/0022-azure-postgresql.md)

Every service runs all the time, as one copy with 0.5 cores and 1 GB of memory. Choose more under **Applications → Environment values → Copies and size in Azure**, separately for each environment, and deploy to apply it. The review shows what Azure will charge for. During an update the old and new copies run next to each other, so for a few minutes you pay for both.

Use more copies only for a service that keeps nothing in its own memory or files. A Redis cache with two copies is two half-filled caches. An ASP.NET Core application with sign-in or forms must first [share its data protection keys](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/overview), for example in its database.

MongoDB and private registries outside Azure aren't supported there yet. A service that keeps files always runs one copy. [How the rollout works](product/decisions/0021-azure-rollout.md)

### Bring your own web server

The [Linux web server pilot](reviews/application-composer/bring-your-own-server.md) lets a workspace owner pair a dedicated Docker host under **Environments → Web server** and deploy saved HTTP applications to separate HTTPS subdomains. Caddy keeps serving when Packboat is offline. The feature is opt-in. The walkthrough includes a disposable local lab, manual DNS requirements and recovery instructions.

### Group or deploy connected services

Open **Applications → Group services or use an example**. Choose **Group existing services** for two running containers connected through **Connect to**. Both stay shared unless you explicitly take ownership. In a [prepared local workspace](../samples/harbor-notes/README.md), **Deploy Harbor Notes** creates the web app with a new MongoDB database or uses a running one. Review both images and storage before confirming once.

Select a node to inspect its deployment, or the arrow to inspect the connection. **Ready** means all members are running and the configured HTTP checks passed. The Harbor Notes check reads from MongoDB. **Ungroup** preserves all containers. **Remove application** removes owned containers in reverse dependency order and retains named volumes. Packboat blocks removal if another application or service still depends on an owned container.

### Run Orchard Core CMS

**Applications → Templates → Orchard Core** starts an application with a PostgreSQL database. It answers the first questions of Orchard Core, and it runs on Azure or in local Docker. [Run it in Azure](orchard-core-azure.md).

The template for **Elsa** is for local Docker. Studio shows `http://localhost:13000` in the address of an HTTP workflow. Replace that part with the address that Packboat shows, and keep the rest, such as `/workflows/hello`.

An earlier page runs one container with SQLite in local Docker. Open it with `?view=deployments&organization=<id>&template=orchard-core`. It describes the upstream 3.0.1 image, local execution target, SQLite database and named Docker volume. Use a native Linux amd64 Docker target. On a compatible target, review the pinned digest and volume, then choose **Confirm Orchard deployment**.

Open the application and complete Orchard’s first-run setup. The reviewed template supplies **SQLite** and the **Blog** recipe. Enter administrator credentials directly in Orchard. The inspector reports the HTTP probe separately from Docker’s process state. Restarting keeps the site. Removing the container retains its volume, and the next reviewed launch can reuse the same data. The local volume contains the SQLite database, media and data-protection keys. [Running Orchard Berth](reviews/handcrafted-portal/orchard-berth.jpg) · [Storage, provenance and recovery](orchard-core-template.md) · [Orchard setup guide](https://docs.orchardcore.net/en/stable/getting-started/) · [Upstream release](https://github.com/OrchardCMS/OrchardCore/releases/tag/v3.0.1)

## Configure a project workspace

After accepting an owner invitation, connect feeds, base images and registries in **Settings**, then add services in **Build**.

1. Add a public CShells-compatible base image by tag or digest. The stock CShells image is suggested for the sample package. From version 0.0.37 it also serves the CSS, JavaScript and images in the `wwwroot` of a package built with `Microsoft.NET.Sdk.Razor`, at `/_content/<PackageId>/`. Anyone who can reach the application can read these files without signing in. A service keeps the base image it was given. To move one to a newer host, add that image here and select it in the service's settings. The sample `hello-host` service then also needs a destination registry, and a feed if it imports packages.
2. Add a NuGet v3 service index if the project will import from a feed. Private feeds use a username and read token. The package endpoint must be on the same origin as the index.
3. Add the local development registry or a public Azure Container Registry with a repository-scoped token in Azure. Then create a project, assign its resources, choose the destination repository, and enter CShells settings. Use the `hello-host` sample settings with `Acme.Hello`.
4. Open the project as a developer. Upload an archive or find an exact version on the assigned feed. In **Package library**, use the title, description, and version to choose a package. Expand **Technical details** for its NuGet ID, source, and checksum. Review the plan, verify the image, and publish the candidate.

Project changes require a fresh plan for the next build. An existing build keeps its reviewed inputs and publishing destination.

Plans resolve each dependency from the assigned project feed when it provides that package ID, with NuGet.org used for other package IDs. The downloadable inputs include the locked graph, package archives, and source and checksum for each archive. The build restores from those reviewed archives. Rivetline checks which packages the selected host already supplies and omits those transitive archives from the image. The runner starts the candidate with networking disabled. Only a healthy image can be published.

To reproduce the assembly, extract **Download build inputs** into an empty directory and run the following commands there. The pinned base must be accessible in its registry. Package restore uses the included feed.

```sh
dotnet new tool-manifest
dotnet tool install ValenceWorks.Rivetline.Cli --version 1.4.0 --source https://api.nuget.org/v3/index.json
dotnet tool run rivetline -- build --recipe recipe.json --lock recipe.lock.json --locked --output ./replay
```

The authored settings are in `context/shells.json`. The lock records the shared packages and the complete NuGet graph. Packboat also verifies the loaded image before it saves the publication archive.

In **Build**, open a service and choose **Add packages** to open discovery. To change the packages already selected, open the service's **Packages** page and choose **Edit build plan**. New searches show stable releases. Turn on **Include prerelease versions** to browse previews. Changing filters keeps the versions already selected. Pick a source and exact release, then add it to the plan. Discovery stays open for more packages. The package library and archive import are available under **Packages**. Feeds without keyword search support exact-ID lookup.

Under **Features**, choose the shell and enable its capabilities. Packboat shows any declared build inputs that need a value. **Configure** lets you add an override. **Reset to inherited value** removes that override from the draft. Advanced shell settings JSON remains under **Configuration**. In **Manifest**, choose **Resolve build manifest** to resolve and freeze the selected packages and shell settings. Inspect the resolved versions and dependencies, then choose **Build image**. A successful build verifies offline host startup and shell activation. **Publish candidate** is a separate action.

Open **Releases** to compare any published candidate in the current repository with `stable`. The comparison shows package versions, base image digests, CShells settings, and build verification logs. Organization owners can assign **Project maintainers**. Owners and assigned maintainers can promote a candidate, including a previous digest, after reviewing both digests. Promotion history records the actor, previous digest, proposed digest, and result.

Automatic builds are off by default. In the project, enable **Automatic builds** and watch the root package of a verified explicit build. Enter an allowed NuGet version range and choose whether to admit prereleases. The portal uses the newest eligible feed version and the pinned base image, shell settings, and dependency archives of the last verified explicit build. **Live work** shows the automatic candidate or the dependency changes that need an explicit build. Verify a fresh explicit build after changing the project settings. Candidate publication and promotion still require their existing actions.

If an automatic attempt fails, open it in **Live work** and choose **Review explicit build** to try the same package version with the current project settings.

Aspire runs the React and Tailwind UI, the ASP.NET Core and CShells API, the Wolverine worker, and the image runner. Keycloak handles sign-in. EF Core uses SQLite by default, and local data and build artifacts live under `.artifacts/dev`. The local registry is unauthenticated and listens on loopback. The local runner shares your Docker daemon and is intended for trusted development inputs.

### Inspect or provision a registry

For the loopback proof of separate publisher and reader permissions, see [Protected image distribution](protected-distribution.md).

Open **Settings → Container registries** to see the registered hosts. Owners can see all organization registries. Members see registries assigned to their visible projects.

With an authorized Azure connection, open **Settings → Container registries** as an owner. Enter the registry name, choose the connection and request a Pulumi preview. Inspect the subscription, region, Basic SKU, resource target and proposed changes before choosing **Approve and create**. The resulting registry shows the recorded provider operation. A changed cloud connection requires a fresh preview.

### Register an existing Container App

As an organization owner, open **Releases → Deployments** on a service whose registry selects an authorized Container App connection. **Existing Container App** shows the scoped resource ID, the latest provider observation and the registry’s provisioning provenance. Choose **Review resource registration** to inspect the organization and target, then **Confirm local registration** to save the reference. The receipt records the owner and registration time. Azure retains lifecycle ownership.

The provider reader verifies the configured app, tenant, identity and container. A stopped app can be registered when its resource configuration is settled. Inaccessible targets and settings that changed during review require a fresh observation. The signed-in browser proof uses a controlled provider and checks that registration leaves both the deployment journal and provider mutation counts intact. [Registration test](../tests/hosted-registration.mjs) · [Azure reader tests](../tests/Packboat.Tests/Hosting/AzureContainerAppTests.cs)

## Manage organization access

1. Sign in as the local `portal-operator` account. Use **Create an organization** to provision the organization's `hello-host` starter project and create its first owner's invite. Use `pilot-owner@example.invalid` for the local owner.
2. Copy the invitation link and open it in a separate browser profile. Sign in as `pilot-owner` and accept the invitation.
3. As the owner, open **Settings → People and access** and use **Invite a member** with `pilot-dev@example.invalid`. Open that invite as `pilot-dev` and accept it to get access to the project. The local accounts use the password `nuplane-local-only`.

Owners can review members and pending invitations, revoke links, give members other roles, and remove memberships. [What each role allows, and how to add your own](access.md#roles). The final owner keeps their role and membership.

For a pilot, [choose a provider for signing in](sign-in.md), and set `Identity:OperatorSubjects` to the approved subject IDs there. Invite issuers copy links and share them privately. Recipients must sign in with the verified email on the link. An invitation expires after seven days and can be accepted once. An operator can replace a pending first-owner invitation before it is used, which invalidates the old link.
