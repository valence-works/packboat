# Packboat

Packboat helps teams compose, build, deploy and operate software across environments. Bring a compatible OCI image from an authorized registry, or build one from reviewed NuGet packages and CShells settings. Open **Projects** to resume a build or release, **Deployments** to review and inspect a running application, or **Environments** to see how services are placed and connected.

[Run locally](#run-locally) · [See the running application](docs/reviews/task-first-workspace/README.md) · [Product and architecture reviews](docs/product/README.md) · [Roadmap](docs/product/roadmap.md) · [Azure deployment guide](deploy/azure/README.md)

![Packboat Projects after sign-in, with labeled workspace navigation and a project list](docs/reviews/task-first-workspace/projects-desktop.png)

## Start with an application

Open **Workbench → Applications → Deploy an image**. Choose an authorized registry, type an image such as `nginx:alpine`, then **Inspect**. For this example choose **Local HTTP**, container port **80** and readiness path **/**. Review the resolved digest and select **Deploy application**. Open the running app or use **Add services** to grow it on the canvas.

Start with **Compose application** for a connected deployment. Choose **+ Add image** or **Use existing** for a running service. Select the consumer, choose **Connect**, and specify the provider, environment variable and address format. Review the resulting addresses, startup order, storage and ownership. See [the local walkthrough](docs/reviews/application-composer/README.md) and [the separate Score experiment](samples/score/README.md).

Use **Workbench → Resources** to create a workspace database server. In **Compose application → Add resource**, connect to that server or create a dedicated one. Packboat gives each connection a separate database and scoped account. [Try the two-application walkthrough](docs/reviews/workspace-resources/README.md) to review impact, change a binding and recover the original data.

To reuse a design, inspect each image and choose **Save version**. Reopen it under **Saved applications** and supply the deployment's secrets, volumes and database servers. **Save new version** leaves running containers unchanged. [See the version walkthrough](docs/reviews/application-composer/versions.md).

Run that version in separate [named Docker environments](docs/reviews/application-composer/environments.md) by choosing an environment when deploying. A workspace owner can open **Applications → Shared settings** to review a setting across services in that environment. [Recover a stopped rollout](docs/reviews/application-composer/rollout-recovery.md) to see which replacements passed readiness and how another workspace owner can take over.

With the [optional local Kubernetes runner](docs/reviews/application-composer/kubernetes.md), open a saved version without persistent mounts and choose **Deployment target** to run the same design in a dedicated namespace. Assign an [existing MongoDB database](docs/reviews/application-composer/kubernetes-databases.md) by selecting its node. The namespace operator manages access. Local Docker stays available.

## Work from projects and environments

Open **Projects** to choose a project or start a new one. The project keeps its build plan, builds, published candidates and releases together. **Build and publish** groups the package, image, publication and local runtime tasks. **Marketplace** opens application templates and links to the project’s Package library. Operators without an organization open organization setup.

Open **Environments** to find configured environments, compare service placements in cards or a table, and carry the selected resource into **Business map**. Use the map to follow a project's configured feed and registry or compare a logical service across environments. The inspector distinguishes the recorded deployment from the provider's current observation. Owners can open **Configure environments and services** from the directory, the map or the Workbench project list. Creating a placement writes the association. Deploying software remains a separate reviewed action. [Map and API contracts](docs/api/connected-system.md) · [Implementation checkpoint](docs/product/checkpoint.md)

In **Business map**, choose **Layered map** to move from environments through configured resources to deployment evidence. **Recorded observations** opens the timestamped connected-service archive. Use **Return to layered map** to resume the same resource selection. With a reviewed HTTP history monitor 2.0.0, the map can show a timestamped observation on the exact monitored relationship. The configured map reports unavailable runtime observations where it has no source. [Layered map and recorded outage screenshots](docs/reviews/layered-environment-map/README.md#signed-in-implementation-evidence)

From an application placement in **Environments** or **Business map**, open its template deployment review in Workbench. Inspect the destination, exact image digest, storage and probe before confirming. Open the recorded launch from the deployment receipt. [Signed-in desktop and mobile walkthrough](docs/reviews/workbench-placement-deployment/README.md)

In **Projects → New project**, start a custom build or use an existing image from a registry or stock template. You can save a custom project with just a name. Choose **Open build plan**, then select a base image when prompted. Saving project settings returns you to the plan to add packages. After verifying a build, connect an organization registry and review the exact destination before publishing. [First project walkthrough](docs/reviews/project-onboarding/README.md)

Choose **Preview monitoring** in Deployments or in **Workbench → Releases** to review adding an HTTP monitor to a saved application. Choose the environment and application, then **Preview changes**. Workbench lists the proposed actions in dependency order. The review shows the expected data impact and what still needs verification before deployment. [Change-preview decision](docs/product/decisions/0003-deployment-change-preview.md)

With the local Docker runner, an owner can also choose a running application and its declared HTTP endpoint, then **Review deployment** and **Approve deployment**. If the connection fails after the monitor starts, open **Preview monitoring → Open monitoring deployments** in Deployments. Select the execution to inspect its receipts. Once the reviewed application is running again, the approving owner can choose **Reconcile and resume**. Packboat checks the existing monitor and retained storage before retrying the connection. [Approval and recovery](docs/product/decisions/0004-connected-monitoring.md) · [See the failed and recovered connection](docs/reviews/connected-monitoring/recovery/README.md)

Open **Connected services** in Workbench Releases or the Business map to inspect a recorded Orchard, PostgreSQL and Uptime Kuma run. Select a service to see its dependencies, retained storage and replacement evidence. Switching views keeps the same run and selection. An owner can save the controlled Docker qualification’s `observation.json` in Workbench. Each record identifies where and when the services ran. [Observation contract](docs/product/decisions/0005-connected-service-observations.md) · [See the three staging views](docs/reviews/connected-services/README.md#signed-in-staging-review)

In **Connected services**, select a heartbeat to see what happened at that instant. The incident assessment names the monitored HTTP route, the service expected to run, direct Blog checks when available, and which dependency was affected. Workbench and the Business map preserve the selected heartbeat when you switch views. [Review the Orchard outage on staging](docs/reviews/orchard-severity/README.md#signed-in-staging-review) · [Severity and dependency rules](docs/product/decisions/0006-observed-severity-and-impact.md)

Two sample business portals use Packboat's locked image plans and share one Aster.Core capability. Beacon Dispatch publishes a driver handover directly. Linden Suppliers publishes a checklist through Elsa. Both reopened their own stored publication across independent Azure staging upgrades. [See the running portals, screenshots and reuse measure](docs/reviews/two-business-portals/README.md)

World and Artisan Harbor are archived design studies. Old links now open the corresponding project, environment, publication, deployment receipt or recorded observation. Browser-local island positions and zoom levels are not configured resources. [Original study and screenshots](docs/reviews/handcrafted-portal/README.md)

## From package to running image

| Step | What you do |
| --- | --- |
| **Choose a package** | Upload a `.nupkg` to your organization's image project, or select an exact version from the project's assigned feed. |
| **Review the plan** | Inspect the resolved dependencies, base image, and CShells settings. Download the build inputs to reproduce the plan with the CLI. |
| **Build and verify** | Choose **Build image**. The runner uses the [Rivetline SDK](docs/reviews/rivetline-build/README.md) to assemble the approved profile, then checks startup offline. **Live work** shows queued and executing operations, the current stage, and streaming logs. |
| **Publish and run** | Publish the verified candidate to the registry, then copy its digest-pinned Docker commands. The sample HTTP feature serves `/demo/hello`. |

![Illustrated build workflow from a NuGet package through a reviewed plan and verification to the registry](docs/images/nuplane-workflow.jpg)

The local preview runs this workflow with two sample organizations and a local registry. The Azure pilot uses private Blob Storage and Azure Container Registry, with an isolated Linux runner per Batch job. With an authorized cloud connection, organization owners can preview and approve a new Azure Container Registry and deploy a verified image digest to a connected Azure Container App.

### Review a hosted deployment

For a project with an authorized Azure Container App, select a published candidate and choose **Review hosted deployment**. Review the exact digest, app, container and current revision, then confirm. **Hosted deployment** keeps the operation in its history. Its provider observation shows which revision and image Azure currently serves and links to the app when it has public HTTP ingress. Opening a saved deployment link restores that operation. [Hosted Berth screenshot](docs/reviews/handcrafted-portal/hosted-berth.jpg) · [Azure setup](deploy/azure/README.md#release-to-staging)

Select **Open Blueprint** on a published image or hosted deployment to see the root package, frozen shell settings, reviewed manifest, verified build and publication together. From the diagram you can reopen the exact source manifest or return to the same candidate or deployment receipt. The sample package declares `GET /hello`; a reviewed shell with path prefix `demo` exposes the declaration as `GET /demo/hello`. Earlier publications retain their build history even when they have no route declarations. [Blueprint walkthrough](docs/discovery/logical-blueprint.md)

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

## Run locally

For the optional [Elsa Core + Scheduling preset pilot](docs/reviews/preset-authoring/README.md), install the qualified Keelchart inputs before starting the local runner. Open **Workbench → hello-host → Build plan**. Package-based builds remain available.

Install .NET 10, Node.js 22, Docker, Docker Buildx with an OCI exporter, and Skopeo. Use a Docker engine with the containerd image store or a Docker Container builder.

```sh
npm --prefix src/Web ci
dotnet pack src/HelloFeature -o .artifacts/packages
dotnet run --project src/AppHost
```

Open `http://localhost:5315` and sign in as `acme-dev` or `contoso-dev` with password `nuplane-local-only`. These are local development fixtures. Each account sees its own organization's `hello-host` project. Use **Appearance** to choose Light, Dark, or follow your system setting. The realm disables public registration.

From **Projects**, open **hello-host → Build and publish** and choose `.artifacts/packages/Acme.Hello.0.1.0.nupkg` using **Choose NuGet package**. Review the build plan, choose **Build image**, then choose **Publish candidate**. Copy the Docker run command from the published candidate, then open `http://127.0.0.1:8080/demo/hello`.

### Launch a published image from the Harbor

Select the **Cargo Yard** on the Harbor map, or open **Release Workshop** from the Workbench project tabs. Choose **View images** if the inventory is collapsed. Search by package, version, tag, or digest. Select an available digest to see its verified source build and publication details.

Choose **Launch container**, or drag the selected image onto the highlighted Berth. Review the generated name, container port and application path, then choose **Launch**. Docker assigns a loopback host port. Use **Open app** to visit that endpoint and **View container logs** for diagnostics. A running process and a passing health check are reported separately.

A Harbor image link carries the exact publication and digest. Follow the source build or plan into Workbench, then use its Harbor link to return to the same record. Refresh or return to the project to inspect the same instance. **Stop container** keeps it on the Berth, **Restart container** starts it again, and **Remove container** asks for confirmation before freeing the slot. The published digest remains in the Cargo Yard for future launches.

### Recover a previous launch

Select the **Service Berth** and open **History** to inspect the inputs, digest, outcome, and diagnostics for a previous launch. Copy the record link to reopen it. If the runner disconnects, a record already read in this session shows when it was last observed.

For the API, read `GET /api/orgs/{organizationId}/projects/{projectId}/berth/launches` for the latest 20 launch records. Append `/{launchId}` to retrieve a particular launch, including one older than the list. Each record contains the reviewed inputs, image digest, last recorded status and any saved diagnostics. `isLatest` identifies the latest launch for that project. These records remain readable during a Docker outage while the local runner and its journal are available. Open the Berth inspector for a fresh runtime observation.

### Deploy an existing registry image

Open **Container registries → Deploy from Docker Hub** to create a one-service application. To follow the standalone example below, open **Deployments → Advanced standalone deployment**. Select a source, enter the repository and a tag or digest, and name the workload. Public Docker Hub accepts both `mongo` and `library/mongo`. Select no endpoint, loopback HTTP with an application path, or loopback TCP. You can also supply one named volume, environment variables, secrets, a container user and a restart policy. Review the resolved platform digest, target and inputs, then choose **Confirm deployment**. Packboat records external verification as **Unknown**.

For a first run, choose **Use MongoDB example**, set the root password under **Environment variables** and keep the other defaults. After deployment, connect to the displayed TCP address with username `admin`, your password and authentication database `admin`. Docker assigns the host port. Use the same volume name to retain data across replacements. An initialized database keeps its original credentials. See the [local pilot and limits](docs/reviews/docker-hub/README.md).

Public pulls are enabled by default on a local development registry setup without explicit source grants. To override this, set `Oci:PublicDockerHub` on both Portal and Runner. Existing operator allowlists continue to apply by default. This source is independent of publishing destinations.

Each **Service name** creates an independent deployment on the workspace Docker network. Named services share network access. Select **Connect to** to pass a running service’s DNS name in a host environment variable. Use the container’s internal port. No host port is needed for a database used only by other containers. Leave the service name blank for the original standalone deployment. Project deployments and templates keep their existing controls.

Try [Harbor Notes with MongoDB](samples/harbor-notes/README.md) to save a note, restart either service and check the result. Select either card in **Deployments** to inspect its endpoint, configuration, launch history or controls. Stopping one service leaves its consumers running, though their connections may fail.

For local development, push an image to the development registry under `packboat/external/<organization-id-without-hyphens>/`. The source selector displays the exact allowed namespace. Operators can authorize additional sources by configuring the same `Oci:Sources:<key>` entry on the Portal and Runner with `OrganizationId`, `Registry` and `Namespace`. An optional `RegistryId` references the organization's configured Azure Container Registry credentials. The review resolves a Linux amd64 or arm64 image compatible with the local daemon before accepting the launch.

### Bring your own web server

The [Linux web server pilot](docs/reviews/application-composer/bring-your-own-server.md) lets a workspace owner pair a dedicated Docker host under **Environments → Web server** and deploy saved HTTP applications to separate HTTPS subdomains. Caddy keeps serving when Packboat is offline. The feature is opt-in. The walkthrough includes a disposable local lab, manual DNS requirements and recovery instructions.

### Group or deploy connected services

Open **Workbench → Applications → Group services or use an example**. Choose **Group existing services** for two running containers connected through **Connect to**. Both stay shared unless you explicitly take ownership. In a [prepared local workspace](samples/harbor-notes/README.md), **Deploy Harbor Notes** creates the web app with a new MongoDB database or uses a running one. Review both images and storage before confirming once.

Select a node to inspect its deployment, or the arrow to inspect the connection. **Ready** means all members are running and the configured HTTP checks passed. The Harbor Notes check reads from MongoDB. **Ungroup** preserves all containers. **Remove application** removes owned containers in reverse dependency order and retains named volumes. Packboat blocks removal if another application or service still depends on an owned container.

### Run Orchard Core CMS

Open **Marketplace → Applications → Orchard Core CMS → Inspect template**. The template describes the upstream 3.0.1 image, local execution target, SQLite database and named Docker volume. Use a native Linux amd64 Docker target. On a compatible, available Berth, review the pinned digest and volume, then choose **Confirm Orchard deployment**.

Open the application and complete Orchard’s first-run setup. The reviewed template supplies **SQLite** and the **Blog** recipe. Enter administrator credentials directly in Orchard. The inspector reports the HTTP probe separately from Docker’s process state. Restarting keeps the site. Removing the container retains its volume, and the next reviewed launch can reuse the same data. The local volume contains the SQLite database, media and data-protection keys. [Running Orchard Berth](docs/reviews/handcrafted-portal/orchard-berth.jpg) · [Storage, provenance and recovery](docs/orchard-core-template.md) · [Orchard setup guide](https://docs.orchardcore.net/en/stable/getting-started/) · [Upstream release](https://github.com/OrchardCMS/OrchardCore/releases/tag/v3.0.1)

## Configure a project workspace

After accepting an owner invitation, use **Base images**, **Package feeds**, **Container registries**, and **Projects** in the workspace navigation rail.

1. Add a public CShells-compatible base image by tag or digest. The stock CShells image is suggested for the sample package.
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

In **Workbench**, choose **Build a new version** or **Edit profile** to open the plan's selected packages. **Find packages** opens discovery. You can also enter discovery from the Supply Depot or from an empty Cargo Yard search. New searches show stable releases. Turn on **Include prerelease versions** to browse previews. Changing filters keeps the versions already selected. Pick a source and exact release, then add it to the plan. Discovery stays open for more packages. The project library and archive import are available under **Packages**. Feeds without keyword search support exact-ID lookup.

Under **Features**, choose the shell and enable its capabilities. Packboat shows any declared build inputs that need a value. **Configure** lets you add an override. **Reset to inherited value** removes that override from the draft. Advanced shell settings JSON remains under **Configuration**. In **Manifest**, choose **Resolve build manifest** to resolve and freeze the selected packages and shell settings. Inspect the resolved versions and dependencies, then choose **Build image**. A successful build verifies offline host startup and shell activation. **Publish candidate** is a separate action.

Open **Releases** to compare any published candidate in the current repository with `stable`. The comparison shows package versions, base image digests, CShells settings, and build verification logs. Organization owners can assign **Project maintainers**. Owners and assigned maintainers can promote a candidate, including a previous digest, after reviewing both digests. Promotion history records the actor, previous digest, proposed digest, and result.

Automatic builds are off by default. In the project, enable **Automatic builds** and watch the root package of a verified explicit build. Enter an allowed NuGet version range and choose whether to admit prereleases. The portal uses the newest eligible feed version and the pinned base image, shell settings, and dependency archives of the last verified explicit build. **Live work** shows the automatic candidate or the dependency changes that need an explicit build. Verify a fresh explicit build after changing the project settings. Candidate publication and promotion still require their existing actions.

If an automatic attempt fails, open it in **Live work** and choose **Review explicit build** to try the same package version with the current project settings.

Aspire runs the React and Tailwind UI, the ASP.NET Core and CShells API, the Wolverine worker, and the image runner. Keycloak handles sign-in. EF Core uses SQLite by default, and local data and build artifacts live under `.artifacts/dev`. The local registry is unauthenticated and listens on loopback. The local runner shares your Docker daemon and is intended for trusted development inputs.

### Inspect or provision a registry from the Harbor

For the loopback proof of separate publisher and reader permissions, see [Protected image distribution](docs/protected-distribution.md).

Open **Cargo Yard → Registry facilities** to see registered hosts and the projects configured to use each repository. Owners can see all organization registries. Members see registries assigned to their visible projects.

With an authorized Azure connection, select **Layout → Draft registry facility**. Enter the registry name, choose the connection and request a Pulumi preview. Inspect the subscription, region, Basic SKU, resource target and proposed changes before choosing **Approve and create**. The resulting facility shows the recorded provider operation and its configured consumers. A changed cloud connection requires a fresh preview.


### Register an existing Container App

As an organization owner, open **Workbench → Releases → Deployments** on a project whose registry selects an authorized Container App connection. **Existing Container App** shows the scoped resource ID, the latest provider observation and the registry’s provisioning provenance. Choose **Review resource registration** to inspect the organization and target, then **Confirm local registration** to save the reference. The receipt records the owner and registration time. Azure retains lifecycle ownership.

The provider reader verifies the configured app, tenant, identity and container. A stopped app can be registered when its resource configuration is settled. Inaccessible targets and settings that changed during review require a fresh observation. The signed-in browser proof uses a controlled provider and checks that registration leaves both the deployment journal and provider mutation counts intact. [Registration test](tests/hosted-registration.mjs) · [Azure reader checks](tests/HostedBerthChecks/Program.cs)

## Manage organization access

1. Sign in as the local `portal-operator` account. Use **Create an organization** to provision the organization's `hello-host` starter project and create its first owner's invite. Use `pilot-owner@example.invalid` for the local owner.
2. Copy the invitation link and open it in a separate browser profile. Sign in as `pilot-owner` and accept the invitation.
3. As the owner, open **Organization access** and use **Invite a member** with `pilot-dev@example.invalid`. Open that invite as `pilot-dev` and accept it to get access to the project. The local accounts use the password `nuplane-local-only`.

Owners can review members and pending invitations, revoke links, switch members between Owner and Developer, and remove memberships. Developers have **Build images** and **Publish candidates** permissions by default. Owners can change each permission independently. The final owner keeps their role and membership.

For a pilot, configure the Keycloak users or federated identities, turn on email verification, and set `Identity:OperatorSubjects` to the approved Keycloak subject IDs. Invite issuers copy links and share them privately. Recipients must sign in with the verified email on the link. An invitation expires after seven days and can be accepted once. An operator can replace a pending first-owner invitation before it is used, which invalidates the old link.

## Exercise the first slice

The end-to-end harness also uses Python 3 and `unzip` to prepare a private NuGet feed fixture and inspect the exported build inputs.

```sh
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web ci
npm --prefix src/Web run build
(cd src/Web && npx playwright install chromium)
npm --prefix src/Web run test:e2e -- Sqlite
npm --prefix src/Web run test:e2e -- SqlServer
```

The harness creates its own Keycloak, registry, and (for the SQL Server case) database containers on loopback. It exercises operator provisioning, owner and developer invitation acceptance, expired and reused invitations, wrong and unverified accounts, and cross-organization access. It then kills the worker after the runner accepts the build and checks that the browser shows the recovered build executing alongside a queued plan. It follows the live verification log and pulls and runs the resulting registry digest. Use a supported x64 Linux host for SQL Server validation. To use an existing Chrome installation locally, set `PORTAL_BROWSER_EXECUTABLE`. Test logs are saved under `.artifacts/tests`.

### Applications journeys

The [Applications workflow](.github/workflows/applications.yml) runs the composer, image catalog, service gallery, saved versions, named environments, shared connections, database grants and web hosting journeys on SQLite for every pull request. Run one locally with its flags from that file, for example `npm --prefix src/Web run test:e2e -- Sqlite --service-gallery`. Web hosting also needs Caddy 2.11.9 on `PATH` or in `PACKBOAT_CADDY`. The Kubernetes and Linux server journeys are not part of CI.

### Environment selection after reload

After building the solution and the web app, run the focused check with
`npm --prefix src/Web run test:e2e -- Sqlite --environment-overview`.
The harness seeds an empty environment using its disposable Owner and verifies selection after reload at 1440 px and at 320 px with touch emulation using its read-only Developer.

The same browser check can be run on hosted staging from a trusted checkout with the web dependencies and Chromium installed. The setup command creates or reuses the empty **Navigation QA Reload** environment in **Packboat #64 Navigation QA**. The verification command checks the inspector, selected link, and route after reload in separate 1440 px desktop and 320 px mobile touch sessions, then confirms sign-out on both.

Point `PACKBOAT_QA_1PASSWORD_MOUNT` at the local `.env` mount for the **Packboat Staging** 1Password Developer Environment. For a release check, set `PACKBOAT_QA_EXPECTED_JS` and `PACKBOAT_QA_EXPECTED_CSS` to the two `/assets/index-…` paths from the staging deployment receipt. Supplying both paths makes the commands fail if staging serves a different bundle.

```sh
export PACKBOAT_QA_1PASSWORD_MOUNT=/absolute/path/to/packboat-staging/.env
node tests/staging-environment-reload.mjs seed
node tests/staging-environment-reload.mjs verify
```

Setup uses the dedicated Owner's `PACKBOAT_QA_FIXTURE_OWNER_USERNAME` and `PACKBOAT_QA_FIXTURE_OWNER_PASSWORD`. That account belongs only to the QA organization. Verification uses `packboat-staging-validation` and `STAGING_VALIDATION_PASSWORD` from the mount. The verifier requires Developer membership with build and publish disabled, confirms the account cannot manage environments, and blocks application writes.

A protected runner can instead inject the matching Owner variables for `seed` and `PACKBOAT_QA_READER_USERNAME` and `PACKBOAT_QA_READER_PASSWORD` for `verify` without using the local mount. Both commands print sanitized JSON with the served asset paths and exit unsuccessfully if a required checkpoint fails.

For schema changes, restore the local EF tool and add a migration for each context.

```sh
dotnet tool restore
dotnet ef migrations add <Name> --project src/Persistence --startup-project src/Portal --context SqlitePortalDb --output-dir Migrations/Sqlite
dotnet ef migrations add <Name> --project src/Persistence --startup-project src/Portal --context SqlServerPortalDb --output-dir Migrations/SqlServer
```
