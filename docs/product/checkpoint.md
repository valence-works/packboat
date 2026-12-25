# Implementation checkpoint

<<<<<<< HEAD
## Composed applications on a real server · step 1 of 6

A workspace without a local runner can now compose an application, inspect images, describe them in the image catalog, and save, reopen and revise versions. Before this, **Applications** showed only "Local Docker is unavailable", so a hosted workspace with a paired Linux server had no way to create a version for it. **Deploy** and **Operate** point to the web server when that feature is on and otherwise say that no target is connected. Pages that still need the runner say so.

Without a target, inspection reads the registry from the portal. It prefers the paired server's platform, then accepts an AMD64 or ARM64 Linux build. A version pins the source manifest as before. The browser receives variable names, ports and volume paths, never image environment values. Reviewing and deploying to local Docker still require the runner.

`npm --prefix src/Web run test:e2e -- Sqlite --design-only` exercises this signed in, with the runner unconfigured, at desktop and phone widths. The registry needs an organization grant (`Oci:Sources`) or `Oci:PublicDockerHub`, and managed databases appear in Design only with Docker Hub access. The Linux server still accepts one stateless HTTP service per version. Several services, PostgreSQL and storage on the server follow in later steps.
=======
## Applications journeys in CI

The [Applications workflow](../../.github/workflows/applications.yml) runs the signed-in journeys that need only local Docker on every pull request and on `main`, using SQLite. Enabling them exposed two outdated tests. The combined rollout now opens the missing secret after choosing an environment, and the image catalog keeps the diagram in view while dragging. Product behavior is unchanged. SQL Server, Kubernetes and the Linux server journeys still run manually.
>>>>>>> origin/main

## Bring your own server · dedicated Linux pilot

Local revision `4d2c078` on `codex/packboat-consolidation` follows `1c01488`. **Environments → Web server** pairs an operator-owned Docker host using an outbound agent. **Applications → Web server** reviews a saved single-service version for an HTTPS subdomain. One workspace can use one server, one DNS zone and one operator-approved image repository or namespace. Docker and Caddy serve the sites independently of Packboat.

The [operator guide and signed-in checks](../reviews/application-composer/bring-your-own-server.md) and [local receipt](../reviews/application-composer/server-result.json) cover two HTTPS apps, enrollment, review invalidation, secrets, failed updates, rollback, offline serving, restart, reconnect and selective removal. Public DNS and certificates, private registry pulls on the host and customer applications still require an explicitly approved live pilot. The next step is a read-only review of the proposed host, image requirements, network and rollback plan with the operator. No remote host access, publication, staging or release change.

## Web application hosting · local Docker pilot

On local branch `codex/packboat-consolidation`, product commit `fdbd438` follows `e056afe`. In **Applications → Operate**, deployment managers can give independent applications HTTPS subdomains on one loopback listener. They can review a switch to an already running replacement, roll back, release the previous deployment and disconnect. Other services stay off the gateway.

The [walkthrough and signed-in checks](../reviews/application-composer/web-hosting.md) cover real TLS on macOS, two applications, a failed replacement, stale review, restart, rollback and independent removal. [Image digests and results](../reviews/application-composer/web-result.json) accompany the screenshots. The separate Docker Orders journey also passed. This is a local pilot with a private issuer. Public domains, remote server onboarding, Kubernetes ingress and staging remain outside this check. No issue, PR or release was created.

## Service gallery and Orders · local pilot

[Try the gallery and inspect the local evidence](../reviews/application-composer/service-gallery.md). Product revision `35e401e` adds a searchable gallery to Design and the existing composer. Operator profiles expand into ordinary saved services, settings and connections. Deployment credentials stay outside the version. The local sample includes an ASP.NET Core API and worker, a managed PostgreSQL resource, a RabbitMQ broker and a Redis cache.

One saved Orders version processed real orders independently on Docker and local Kubernetes. The checks cover incompatible wiring, database reads after cache loss, and processing a new order after restart. The operator supplied the namespace database. Public routing, domain automation, a vendor marketplace and production operations remain separate. No publishing or staging changes.

## Design, Deploy and Operate · local Applications pilot

[Try the three tasks and review the local checks](../reviews/application-composer/tasks.md#try-it-locally). Product commit `a13c912` separates the Applications home into three bookmarkable views. Design opens the composer and saved versions. Deploy asks for a destination and outstanding inputs for an exact version, with direct image and ACS import paths. Operate lists deployments by target and health, links back to their source versions and keeps imported placements accessible. The workspace menu collapses on small Applications screens.

The saved design, deployment review, target adapters and lifecycle actions keep their existing contracts. The combined editor remains available. The separate Deployments page still handles placement receipts and advanced standalone operations. This is local work with no publication or cloud rollout.

## Application inputs and task navigation · local pilot

[Walkthrough, screenshots and verification](../reviews/application-composer/metadata.md). Local product commit `368f8ef` combines the application pilot with the Rivetline runner and CShells profile work from `e660185`. Applications now groups the first actions under Design, Deploy and Operate. The ACS importer and independent image catalog use the same input summary. The selected requirements file and each image description keep their own identity. Owners can describe typed settings on an existing image, reset overrides and supply secrets at deployment.

The signed-in SQLite checks exercised the shared PostgreSQL import in two isolated Docker environments, a manual and described relay, MongoDB and two MQTT providers. The split assignment was inspected in the browser and reconfigured with the headless pilot. Harbor Supply ran from one version on Docker and disposable Kubernetes. The ACS path still uses authorized placements and the existing pilot adapter. The canvas remains the entry point for authoring reusable image compositions. No cloud rollout or release is included.

## Rivetline runner · [#123](https://github.com/valence-works/packboat/issues/123)

[Decision 0008](decisions/0008-rivetline-runner.md) replaces the image builder and starts with fresh pre-release application data. The runner now prepares and replays a Rivetline lock, checks the running image without network access and saves the verified archive for publication.

On Linux ARM64, the [published SDK and CLI](https://github.com/valence-works/rivetline/releases/tag/v1.4.0) replayed an Acme.Hello plan against the [published CShells 0.0.36 host](https://github.com/valence-works/cshells/actions/runs/51419396268) pinned at `sha256:a04eab6fbe45d1c0b8c68b24513324d20648b5abe5f389b9ecb90b1538eec059`. The restore graph retained both shared contracts. Neither transitive archive went into the image. After reloading the verified archive, the image ID matched and the named route returned the configured greeting offline. Changing the authored settings, host package lock or package bytes prevented publication.

The [cross-host checks](../../tests/cross-host/qualify.py) covered a custom host and an Elsa host. The [portal exercise](../../tests/cross-host/qualify-portals.py) built and reloaded two releases each for Beacon and Linden. The Azure runner image also completed two separate local jobs using only the exported plan for the build. These checks used a loopback registry. A live Azure Batch deployment remains unverified.

## Shell profile inspection · CShells 0.0.36

[PR #122](https://github.com/valence-works/packboat/pull/122) builds on [#121 at f3bbd09](https://github.com/valence-works/packboat/commit/f3bbd0917e877a3b2d1d6b8538cb6b77855f4c61). The [sparse settings review](https://github.com/valence-works/packboat/issues/77) uses the selected packages' partial catalog. Review validates named values in their original JSON types and stores the authored references. The target host determines feature availability.

The portal, native witness and cross-host checks use CShells 0.0.36. On local Linux ARM64 containers, the [custom and Elsa host checks](../../tests/cross-host/qualify.py) preserved `$value:Route` in the plan and served the resolved route before and after restart. At that checkpoint, the older stock image still used CShells 0.0.31. The Rivetline runner above now uses 0.0.36 for the Hello sample as well.

When package metadata identifies a runtime input, the existing draft cleanup removes its value. If another setting in that shell still references the value, the developer supplies a non-sensitive replacement in the same notice before saving. Keep the references and unrelated inputs intact. Until repair, keep the draft in memory and clear any unsafe tab copy. The browser check must cover both the automatic save and explicit cleanup, including recovery after reload.

The signed-in SQLite profile check covered missing values, typed overrides, required and optional dependencies, runtime-only draft cleanup and unchanged build inputs. The published Jint 4.0.24-preview plan also built and verified on the stock image. Separately, the [native witness](../../tests/profile-settings-native/shells.json) bound a named depth of 42 in the explicit-null and reset shells and evaluated JavaScript to 42 in all three shells. [Reproduction steps](../reviews/profile-settings/README.md#reproduce-the-checks)

## Private Kubernetes readiness · local qualification

[Open the operator guide, walkthrough, screenshots and receipt](../reviews/application-composer/managed-kubernetes.md). Product `761de81` adds opt-in managed mode to the existing runner. Deployment managers review namespace access, isolation, image delivery, database assignment and resource limits. They confirm continuous operation when it changes the saved restart behavior. Docker and the default standalone Pod path remain available.

SQLite run `sqlite-FnBAoy` deployed the same Harbor Supply v1 on Docker and a disposable kind cluster, with three authenticated workload pulls and no workload preload. The replacement Order Desk Pod read the first order and published a second one over MQTT. Redeployment retained both orders. Removing either target preserved the other. The standalone relay regression passed in `sqlite-ctJSpF` and the original standalone Harbor Supply journey passed in `sqlite-3vNBpA`. The [remaining AKS checks](../reviews/application-composer/managed-kubernetes.md#first-aks-check-after-approval) include live identity, registry access, admission and network enforcement. No live deployment, publication outside the local fixture or provisioning was performed.

## Compose once, deploy anywhere · local Docker and Kubernetes

[Try Harbor Supply, compare the reviews and inspect the receipt](../reviews/application-composer/harbor-supply.md). Product `6be27e7` keeps one saved diagram and checks the same catalog requirements on both targets. A Kubernetes review names the namespace, internal addresses and operator-provided database access. Changing the catalog invalidates an earlier approval.

The local SQLite run `sqlite-8MQxLc` used the same saved version and three workload digests on Docker and a disposable kind namespace. Both accepted real MongoDB writes and delivered the matching MQTT messages. The test removed the deployments independently and recovered the namespace order on redeployment. The Docker composer and guided-composer regressions passed. The preview uses local port forwards and test data. Cloud deployment, provisioning and release holds are unchanged.

## Image catalog and visual connections · local Docker

[Try Harbor Supply and see the evidence](../reviews/application-composer/catalog.md). At `ced024e`, owners can inspect authorized images, describe inputs and offers, and import or export local descriptions. Authors can add images and wire compatible endpoints by dragging, clicking or using the keyboard. In a saved, reopened and reviewed deployment, Order Desk persisted a new order in MongoDB and Dispatch Board received the same order over MQTT. The workspace catalog remains opt-in. The pilot changes no Kubernetes, cloud, publication, staging or Elsa GA decisions.

## Guided application composition · local Docker

[Guide, screenshots and focused checks](../reviews/application-composer/intelligent.md). On the local multi-target branch based on `fb21d75`, choosing or inspecting an image with an approved description reveals its required provider. The canvas explains compatibility and supplies ordinary connections for review. The Docker target checks those connections again against the resolved images. Harbor Notes used a scoped MongoDB database. Orders and Shipping shared Mosquitto or EMQX for live and retained delivery. Unknown images retain manual configuration. The optional workspace catalog is a local experiment. No external publication, staging, release or Elsa 4 GA changes.

## Saved applications on Docker and Kubernetes · local pilot

[Open the guide, screenshots and receipts](../reviews/application-composer/kubernetes-databases.md). A deployment manager can select a namespace-approved database on the application diagram. The saved version stays portable. Deployment review shows access and ownership. Only the runner accesses the configured namespace. The operator owns the database, actual permissions and immutable credential references.

The local runs used macOS 27.0.1 arm64, Docker 29.8.2, Linux arm64, kind 0.30.0 and Kubernetes 1.33.4. The SQLite database pilot at `8889c76` and the SQL Server database pilot at `ef794eb` ran Harbor Notes, Reporting and Customer Portal on the same saved versions and image digests across targets. Each used a separate local MongoDB instance per target. The reader saw the writer’s notes and could not write. The third application kept its own data. A replacement missing its Secret failed, the original survived a runner restart, and a reviewed replacement using a second endpoint read the same data. The test refused stale approvals and kept the operator’s resources intact during application removal. The separate relay and quick composer checks passed at `cb4a11a`.

Use side-by-side replacement only for applications that allow concurrent versions. The coordinated settings, secret and endpoint rollout workflow remains Docker-only. The namespace pilot does not provision storage, switch external traffic or rotate database accounts. Full-suite and independent review remain outside this local qualification. The existing preview is on its original revision. No live deployment, publication or release changes. Keep #64 open and staging on hold. Elsa 4 GA remains independent.

## Reviewed rollout recovery · local Docker

The [recovery walkthrough and evidence](../reviews/application-composer/rollout-recovery.md) cover product `4cef834` and the corrected combined test at `73b1505`. Any current workspace owner can review the actual services and approve recovery. A change of approver stops further work until a fresh review. The previous credential cannot be restarted after its owner reports revocation.

SQLite and SQL Server each passed the saved-version, named environment, shared setting, protected rotation, interrupted recovery and combined three-application journeys. Harbor Notes and Reporting kept their roles after a failed second replacement, recovery, retry and endpoint change. Customer Portal retained its override and its container. The SQLite quick path also passed from one image to three services and back through removal. These results cover the local Docker target. Existing deployments and release holds are unchanged.

## Shared database connections · local Docker

Local product revision `f7a667a` adds **Resources → Shared connection** for a named Docker environment. One review changes the private endpoint for Harbor Notes and Reporting on the same MongoDB server. Each application retains its database allocation, scoped account, role and image digest. Customer Portal keeps its override and its running container. [Decision 0014](decisions/0014-shared-connection-endpoints.md) describes the limits on verified aliases and automatic replacement.

The [operator guide and evidence](../reviews/application-composer/shared-connections.md) cover real MongoDB reads and writes with both portal stores. The SQLite follow-up at `b3831e7` revoked Reporting’s grant after review. Packboat rejected the stale switch before changing any service. The stateless Kubernetes check ran independently on a disposable cluster.

A current workspace owner can now [review recovery](decisions/0015-rollout-recovery.md). Kubernetes shared configuration and managed database storage remain separate. The existing preview and deployments are unchanged. Staging and publication stay on hold, issue #64 stays open and Elsa GA remains independent.

## Owner-reported credential revocation · local Docker

Local product revision `1823fcc` adds **Shared secrets → Report revocation at issuer**. Packboat blocks new delivery and rollback, flags affected services, leaves running containers in place and disables automatic restart. Failed or interrupted replacements never restart a reported version. An approved replacement preserves the pin policy. The [recovery evidence](../reviews/application-composer/protected-secrets.md#recover-after-revocation-at-the-issuer) includes the signed-in SQLite and SQL Server tests, a narrow-screen review and the separate stateless Kubernetes regression.

## Protected secret grants and routine rotation · local Docker

On local product revision `1708ed4`, **Applications → Shared secrets** lets a workspace owner grant a named secret to one saved version, service, input and environment. A deployment manager can select Follow or Pin on the saved version without reading the value in Packboat. [Decision 0013](decisions/0013-protected-secret-grants.md) covers reviewed rotations for the same recipient. A new application version requires a fresh grant.

The [signed-in evidence and operator guide](../reviews/application-composer/protected-secrets.md) cover authentication, role boundaries, stale approvals, pinning and recovery while the old credential remains valid. The local Docker, MongoDB and isolated Kubernetes regressions ran separately. The existing preview and its deployments remain unchanged.

## Named Docker environments and reviewed settings

On local product revision `ad7790a`, a workspace owner can deploy the same saved application to isolated named Docker environments, open **Applications → Shared settings**, and change an ordinary value across opted-in services. Follow, Pin, Override and Reset keep the saved application immutable. The [signed-in evidence](../reviews/application-composer/environments.md) covers SQLite and SQL Server, real Docker responses, separate networks and volumes, stale approval, failed readiness, recovery after interruption and a fresh isolated Kubernetes regression with SQLite. Kubernetes shared settings remain open.

## Read-only access for a saved application · local Docker

On local product revision `209be0d`, a workspace owner can open **Resources → Grant read-only access** and choose the exact saved version, service and database requirement. Open that version in **Applications** and choose **Use existing allocation** when assigning the server. [Decision 0011](decisions/0011-allocation-grants.md) allows redeploying that version with a new account. A newer version requires another grant. Private databases remain the default.

The [signed-in MongoDB proof](../reviews/workspace-resources/README.md#results-on-local-docker) passed with both Packboat stores. Reporting read Harbor Notes data, MongoDB denied its write and Customer Portal used a private database. Revocation cut off the running reader's access. Removing either application first kept the other working. The final unbind retained two records and zero scoped users.

## Stable database allocations · local Docker

Product revision `90f79f0` preserves the [identity of a database](allocations.md) across credential rotation and can reopen existing receipts without rewriting them. **Applications → Connection → Database** and **Resources** show the allocation ID in the details. Ambiguous or missing ownership blocks changes and removal. The [local evidence](../reviews/workspace-resources/README.md#allocation-identity) covers SQLite and SQL Server, real MongoDB data, isolation, credential rotation and recovery. No change was applied to the existing preview.

## Kubernetes in the local runner

Local implementation and first cluster evidence are in `8818b50`. A [fresh cluster check with SQL Server](../reviews/application-composer/kubernetes-sqlserver.json) passed on `90f79f0` after the allocation changes. The [stateless regression with SQLite](../reviews/workspace-resources/grants-kubernetes-regression.json) passed again on `209be0d` after read-only grants were added on Docker.

With the optional [namespace-scoped runner module](decisions/0010-kubernetes-runner.md), open a saved stateless version, select the target and review both deployments under **Applications**. The [signed-in local proof](../reviews/application-composer/kubernetes.md) ran the same version and digest on Docker and a disposable kind cluster, verified a peer read and scoped secret, rejected stale and replayed reviews, cleaned up a partial failure after a runner restart, and preserved the original Docker deployment. Database grants, storage and configuration rollouts on Kubernetes remain open.

## Saved Harbor Notes with MongoDB · Docker

The [signed-in test](../../tests/saved-resource.mjs) on local product revision `e9b48f5` closed the gap between the saved-version check and the original MongoDB pilot. Local commit `92bed1e` records the [review](../reviews/workspace-resources/saved-resource-review.png) and [redacted runtime evidence](../reviews/workspace-resources/saved-resource.json). These checks stay distinct from Kubernetes qualification and the independent PostgreSQL work.

## Saved application versions · local Docker

On the consolidated local baseline `0a40490`, **Applications → Save version** records an immutable application design. Open any version, supply secrets, select storage and assign a database server at deployment. Saving edits leaves existing deployments alone. [Decision 0009](decisions/0009-application-definitions.md) records the boundary between the editor, portable inputs and deployment. The [walkthrough and signed-in checks](../reviews/application-composer/versions.md) cover Docker deployments with both SQLite and SQL Server as Packboat stores, as well as the limits of the database authoring test.

This work remains local and independent of Elsa GA. Local Docker is the default target. Importing Score workloads or ACS bundles into the editor remains future work.

## Multi-target preparation · local Docker baseline

The local merge `d21c77e` joins the Docker composer and workspace resources (`388976d`) with the project setup handoff (`5284f23`). The [target selector](../../src/Portal/ContainerApplicationEndpoints.cs) now rejects repeated targets before dispatch. Existing requests without a target still select Local Docker. The [signed-in check](../../tests/application-composer.mjs) verifies that an ambiguous or unknown target cannot start a service with a valid approval.

The [local verification record](../reviews/application-composer/README.md#multi-target-baseline) distinguishes the tests repeated on this branch from the earlier MongoDB pilot. The subsequent saved application work builds on this baseline.

## Workspace resources and scoped bindings · local Docker

**Workbench → Resources** lists workspace and dedicated database servers, their consumers and removal impact. **Applications → Compose application → Add resource** creates a scoped connection for a new service. Existing standalone deployments keep their original ownership. [Local walkthrough and evidence](../reviews/workspace-resources/README.md) cover two independent applications on one server, database isolation, outage recovery, reviewed reconfiguration using the same image, failed readiness, runner interruption and independent removal. See the [interaction sketch](workspace-resources.md) and [browser test](../../tests/workspace-resources.mjs). This is a local pilot, independent of hosted delivery and Elsa GA.

## Application composer · local Docker

**Workbench → Applications** opens a single-image deployment or a multi-service canvas. Both save the same application model. Add new services without replacing existing launches, connect providers by workspace DNS, and inspect ownership, shared use, status and HTTP checks. [Review the local tests and limits](../reviews/application-composer/README.md). [The separate Score experiment](../../samples/score/README.md) connects two unchanged images using an independently supplied MongoDB provisioner. Packboat does not execute uploaded provisioners. This work runs on an existing local Docker target and is independent of Elsa GA.

## Applications on local Docker

On Packboat base `5791b32`, **Workbench → Applications** groups an existing connected pair or deploys Harbor Notes with a new or shared MongoDB service. Select either container or the connection to inspect it. Application ownership determines what removal can change. Ungroup preserves all services. See the [local review and browser evidence](../reviews/container-applications/README.md). This owner-requested pilot is separate from project releases and Elsa GA.

## Concurrent local container services

Packboat now runs multiple named registry images in a workspace with separate receipts, controls and histories. **Connect to** supplies the selected service name through an environment variable. The [signed-in MongoDB and Harbor Notes pilot](../reviews/container-services/README.md) verified a saved note, independent restarts, outage recovery, stale review rejection and selective removal. The original standalone slot remains available. This is a local Docker pilot independent of hosted delivery and Elsa GA.

## Public Docker Hub and generic containers · local pilot

On base `370eeb0`, owners and authorized builders can review a public Docker Hub image and deploy it locally with an optional loopback HTTP or TCP endpoint, named volume, variables, secrets, user and restart policy. The [signed-in proof](../reviews/docker-hub/README.md) covers the existing HTTP path, MongoDB authentication and recovery of stored data after container replacement on ARM64. The preview keeps the existing single organization slot. [Decision 0008](decisions/0008-image-build-providers.md) keeps this path independent of image assembly. No hosted deployment, publication or Elsa GA dependency.

## Cel-shaded harbor · local review

On Packboat base `65fb1c1`, the owner selected a cel-shaded update to the [original art direction](https://github.com/valence-works/packboat/issues/17). The shared library now draws scalable icons, scenery and incident signals. The [local review](../reviews/cel-shaded-harbor/README.md) includes actual-size artwork, desktop and narrow screenshots and the signed-in SQLite replay. Recorded severity still follows [decision 0006](decisions/0006-observed-severity-and-impact.md). No deployment, permission or routing changes.

## Phase 6.9 · Change and recover a Packboat-authored release

On Packboat base `5de1a25`, the change review identifies the deployed build, affected consumers and unchanged environments. The [signed-in proof](../reviews/authored-recovery/README.md) switched an earlier release's Staging database, interrupted a restore, verified automatic recovery and restored the original binding. Development stayed running. Both Staging histories were preserved without rebuilding. The local pilot retains one previous deployment per environment.

## Phase 6.8 · Self-service PostgreSQL setup

On Packboat base `70d66e6`, builders can review and provision isolated local PostgreSQL environments from a published application release. The runner uses a trusted deployment profile and generates credentials for each placement. Deployment remains separately reviewed. The [signed-in proof](../reviews/self-service-environments/README.md) covers Development and Staging, isolation after restarts, exhausted network pools and retry. Storage is disposable.

## Phase 6.7 · Publish and deploy a Packboat-authored release

On Packboat base `38f519c`, the [signed-in deployment proof](../reviews/authored-release/README.md) published the existing Essentials + Decisions preset build to the local registry. Development and Staging ran the same pinned release with independent PostgreSQL grants. Both completed the workflow and decision checks, retained isolated data across independent application restarts and left the imported release running. The pilot uses disposable local databases.

## Phase 6.6 · Author from installed presets

On Packboat base `5791b32`, project builders can select an installed preset in Build plan, add a capability, review the feature change and shared logical connections, and build through the Rivetline SDK. The [local authoring proof](../reviews/unified-presets/README.md) covers Core with Scheduling and Essentials with Decisions. Keelchart generated the same requirements bytes as the qualified Studio build. The new builds reached release review. Publication and environment grants remain separate.

## Phase 6.5 · Change and restore a release binding

On Packboat base `c649bff`, builders can review a shared PostgreSQL change in one environment, switch to an empty approved database and restore the retained container with its original database. The [signed-in Staging proof](../reviews/release-recovery/README.md) covers a failed replacement with verified automatic recovery, switching both consumers, independent data and explicit restore on the same port. Development remained online. The local pilot retains one previous container, does not migrate data and remains independent of Elsa 4 GA.

## Phase 6.4 · One immutable release in Development and Staging

On Packboat base `2b80c3d`, builders can deploy a published release to a second prepared environment from Build plan. The [local two-environment proof](../reviews/release-environments/README.md) records independent PostgreSQL bindings, purchase approvals, isolation and application restart readback for Essentials + Decisions. The original release, build evidence and Development container were retained. This is a local pilot with disposable stores and no Elsa 4 GA dependency.

## Phase 6.3 · Deploy a release with shared PostgreSQL

On Packboat base `e5e911e`, a builder can publish a verified Rivetline import, select a prepared PostgreSQL database and review the consumers sharing it before deploying by digest. The [local proof and setup](../reviews/release-bindings/README.md) cover Essentials + Decisions, persisted purchase approval after an application restart, stale review rejection and redeployment to a fresh database. Scope is one server, one logical connection and disposable local storage. This pilot is independent of Elsa 4 GA.

## Phase 6.2 · Deploy a published release locally

On Packboat base `fb5c54c`, builders can review a published application release, deploy every named image by digest to local Docker, inspect readiness and remove only that deployment. [Local deployment evidence](../reviews/application-deployment/README.md) covers a browser launch, scheduling executions, removal and a fresh deployment of the same two immutable images with the build untouched. This pilot uses operator-installed settings and temporary storage. Releases with additional requirements still need a binding workflow.

## Phase 6.1 · Publish a preset build locally

On Packboat base `370eeb0`, project publishers can review a verified preset build and publish all named images as one digest-pinned application release. The [local registry proof](../reviews/application-release/README.md) covers Core with Scheduling, registry readback, failure before the final manifest and retry. The pilot leaves deployment, stable promotion and Elsa 4 GA independent.

## Preset and capability authoring · local pilot

On Packboat base `65fb1c1`, a signed-in project builder can select Elsa Core, optionally add Run on a schedule, review Keelchart's plan and build both locked images through the Rivetline SDK. [Evidence, installation and limits](../reviews/preset-authoring/README.md) include stock and scheduled Server runs, the unchanged Studio manifest, a recurring start, manual and repeated Timer executions, scope checks and the observed restart requirement. The local pilot stops at verified downloads. It leaves hosted delivery, #117 and Elsa 4 GA unchanged.

## Rivetline build provider

On Packboat base `8fda7e7`, [decision 0008](decisions/0008-image-build-providers.md) now has its first implementation. Both runner entry points use the Rivetline 1.0.0 SDK for custom image assembly. The [local ARM64 proof](../reviews/rivetline-build/README.md) covers reviewed input checks, a private feed, offline startup, publication, HTTP, locked replay and refusal of changed inputs. Existing registry images and the Studio import pilot bypass the provider. No hosted rollout, change to #117 or Elsa 4 GA dependency.

## Phase 5.9 · Interactive Studio build to Packboat deployment

On Packboat base `357638f`, the opt-in local preview connects a trusted Rivetline Studio recipe to two independent placements. Owners select a verified build and a prepared PostgreSQL database, review the consumers, explicitly deploy and recheck readiness. The [signed-in proof](../reviews/interactive-import/README.md) shows one fresh Essentials + Decisions build deployed twice with different databases, workflow and decision execution, isolation and restart readback. The standalone Phase 5.8 import also passed. Local ARM64 only, with disposable data and development identity. No hosted deployment, issue, release or change to Elsa 4 GA. [Decision 0008](decisions/0008-image-build-providers.md) records the separate SDK integration.

## Phase 5.8 · Rivetline requirements import

On Packboat base `e6622f0`, an organization owner can import Rivetline’s original `application-requirements.json` in **Deployments**, review how each consumer will use the placement’s PostgreSQL database and confirm deployment. The local operator separately approves the image and prepares each placement and grant. The [signed-in run and reproduction steps](../reviews/requirements-import/README.md) cover the same ARM64 image and file in Development and Staging, different databases, workflow and purchase approval execution, isolation and readback after restart. A separate headless run used the split export to exercise recovery and a reviewed database change. The existing signed-in connection change test also passed. This opt-in local pilot leaves hosted delivery, #117 and Elsa 4 GA unchanged.

## Application requirements pilot · signed-in connection changes

On Packboat base `7acc66f`, the opt-in local deployment page shows an owner which consumers will change, which keep their database, and how startup recovery works. The [browser proof and receipt](../reviews/connection-change/README.md) cover the Deployments entry point, desktop and narrow review, access boundaries, stale approval, verified recovery, a fresh review and a successful switch on the same ARM64 image. The operator prepared the destination separately. No hosted deployment, issue, release or Elsa 4 GA change accompanies this pilot.

## Application requirements pilot · local reconfiguration

On Packboat base `3889f12`, the [Phase 5.5 pilot](../../tools/RequirementsPilot/README.md#phase-55--change-only-the-decisions-binding) changed the explicit Decisions binding on one disposable ARM64 placement. The [receipt](../../tools/RequirementsPilot/reconfiguration-receipt.json) records six refusals, restoration of the previous container after a missing database prevented activation, a newly reviewed switch to a separately prepared database, and readback after restart. All four workflow executions remained on the original primary. The platform image digest and split application manifest stayed fixed. This headless stop/start exercise leaves portal and hosted deployments, #117 and Elsa 4 GA scope unchanged.

## Application requirements pilot · local ARM64

On Packboat base `dc07cdafb2699b9f0569911ea8266d9c34c5840b`, a [headless qualification](../../tools/RequirementsPilot/README.md) consumes a single Keelchart application requirements manifest against two disposable Packboat placements. Both use the Phase 5.3 Essentials + Decisions image. Each gets its own PostgreSQL assignment. The [receipt](../../tools/RequirementsPilot/receipt.json) records SQL isolation, workflow results, restart readback and seven refusals. This separate experiment leaves the Workbench template, signed-in portal, hosted environments, #117 and Elsa 4 GA scope unchanged. No issue, PR or rollout accompanies the local proof.

## Package selection to build review · implementation candidate

With packages selected, **Review build plan** opens the existing Manifest section directly from discovery, Packages, Features or Configuration. Review shows the exact selected versions, known draft blockers and the server's diagnostic for a missing confirmed input. Optional settings remain available in Configuration, and resolving a manifest remains an explicit action before building. The signed-in SQLite proof used published Jint without tuning and verified the resulting image. It also checked a missing declared build value, draft recovery and separate publication review. [Architecture review and screenshots](../reviews/build-plan-review/README.md) · [Open #76](https://github.com/valence-works/packboat/issues/76) · [Required-input semantics in #77](https://github.com/valence-works/packboat/issues/77)

## Custom project setup · implementation candidate

After saving a custom project, the confirmation focuses the next step, **Open build plan**. The plan prioritizes **Choose a base image** when an owner can resolve that prerequisite and keeps **Add packages** available. Saving or cancelling opens the same plan. The signed-in SQLite proof exercised desktop and 320 px sessions, developer access, cancelled settings, reload, and the return to package discovery. The local onboarding scenario built a verified image and published the same candidate after a separate destination review. [Journey review, screenshots and verification](../reviews/project-build-handoff/README.md) · [Open #104](https://github.com/valence-works/packboat/issues/104) · [Open #64](https://github.com/valence-works/packboat/issues/64)

## Reviewed Workbench PostgreSQL · implementation review

A signed-in owner reviewed a named primary PostgreSQL assignment and a paired diagnostics exception on one disposable Development placement. The runner preserved the pinned Workbench ARM64 manifest and applied the approved read-only shell overlay. Both workflows completed and remained readable after restart. The exact execution rows were in primary PostgreSQL, and scoped EF validation matched both stores with zero pending migrations. The follow-up guard authorizes bootstrap only on an isolated disposable target with independently verified empty stores. The guarded run passed. The Architecture-approved disposable follow-up prepared all six native auxiliary SQLite modules before the first container start. The fresh launch reached HTTP readiness under `Validate`, linked to its Development placement and completed a signed-in workflow. The new and prior executions remained readable in primary PostgreSQL. Scoped EF validation matched both stores with zero pending migrations. Ordinary auxiliary-store lifecycle and canonical resource reconciliation remain open. Review now shows the migration policy and preparation revision. An unprepared Validate grant, access-file drift or extra member on the dedicated bridge blocks confirmation. [Final signed-in review and Validate proof](../reviews/workbench-postgresql/README.md#review-follow-up-qualification) · [Open #78](https://github.com/valence-works/packboat/issues/78)

## Guided first project · implementation review

An organization owner can save a named custom project before choosing a base image, package feed or destination. Stock Elsa Essentials opens its existing pinned deployment review from the same starting choices. The signed-in custom run resumed the draft after sign-out, built a verified image without a registry, then connected one and explicitly published the same build. A publisher without resource setup access could ask an owner to make the connection. The owner reused the feed and registry in a second project. [Desktop and 320px screenshots and receipt](../reviews/project-onboarding/README.md#signed-in-implementation-evidence) · [Open #104](https://github.com/valence-works/packboat/issues/104)

## Task-first workspace · signed-in staging verification

A signed-in member starts on **Projects** and can open a build plan, environment or deployment by name. Project build and publish, the real application catalog and stock/registry deployment reviews no longer render the island or district. Old World and Harbor links now open their conventional destinations and retain real resource or record IDs. Cosmetic values do not become operational resources. The disposable fixture qualified the navigation at desktop and 320 px. [Desktop and 320px screenshots and test receipt](../reviews/task-first-workspace/README.md#signed-in-implementation-evidence) · [Open #64](https://github.com/valence-works/packboat/issues/64)

On 6 December 2026, fresh sign-ins at the staging root opened **Projects** at 1440 px and 320 px on commit `1cb719214021b2fc552304dd0577225be9110cca`. The QA Developer account opened `hello-host`, visited **Environments** and returned to **Projects**. Harbor bookmarks opened **Build plan**, **Package library**, **Published images** and **Local runtime** with **History** selected. The fixture has an empty environment directory and an unavailable runtime target, so the staging evidence covers the destinations and retained project context. [Signed-in staging screenshots and receipt](../reviews/task-first-workspace/README.md#signed-in-staging-verification) · [CI on main](https://github.com/valence-works/packboat/actions/runs/47579854505)

## Workbench placement deployment review · implementation review

A signed-in owner opened Elsa Essentials Staging from **Environments**, reviewed the exact image and target, checked the new Docker volume and probe, and confirmed with the keyboard. Workbench shows those facts in the main content area with small entity icons. The receipt separates application HTTP readiness, Docker container health and the explicit placement link. The owner reopened the exact launch record after reload and returned to the placement receipt with Back. The controlled proof also checked read-only access, cancellation, stale review, retry after a failed link and the 320px layout. [Signed-in desktop and mobile captures](../reviews/workbench-placement-deployment/README.md#signed-in-implementation-evidence) · [Open #64](https://github.com/valence-works/packboat/issues/64)

## Placement-attributed HTTP observations · implementation review

The layered map follows the monitored HTTP relationship to its exact environment placement and approved execution. A controlled Docker run showed HTTP 200, then an attributed 503 on the same path, then recovery. The map localized the impact to the HTTP dependency. The signed-in proof kept expected stop, stale, unavailable and unknown separate, including a retained sample from an earlier relay generation and a late provider reply after the monitor placement was detached. [Architecture and evidence](../reviews/layered-environment-map/placement-observation-review.md#signed-in-controlled-evidence) · [Open #64](https://github.com/valence-works/packboat/issues/64)

## Layered Business Map · implementation review

A signed-in developer opened the optional **Layered map**, selected Staging and followed an explicit relationship to a service placement. Switching to an environment without a placement kept the logical service selected. From **Deployment evidence**, the developer opened an organization-level historical recording and returned to the original placement. In the archived Orchard drill, heartbeat #6 identifies a direct Critical Orchard failure, a Degraded HTTP dependency, Reporting Kuma and Unknown PostgreSQL. The map shows the source and UTC time. Planned stop and recovery remain distinct. A manual toggle and operating-system reduced motion leave the status text and static cues visible. [Architecture review and screenshots](../reviews/layered-environment-map/README.md) · [Open design issue #64](https://github.com/valence-works/packboat/issues/64)

## Environment directory · implementation review

Open **Environments** from the workspace rail to compare configured environments in cards or a searchable table. A signed-in developer filtered service placements, inspected Staging, and carried the exact placement into Business Map and back. Bookmarks and browser history restore the directory state. Runtime observation reads **Unavailable** because the organization system read reports configured relationships. An owner opened the existing configuration form and created an environment. The signed-in inspection recorded zero writes. [Desktop, tablet and 320px evidence](../reviews/environment-overview/README.md#signed-in-implementation-evidence) · [Open design issue #64](https://github.com/valence-works/packboat/issues/64)

## Shared resource inspector · implementation review

A signed-in developer selected one logical service in Business Map, changed its environment in Workbench Releases and reopened the same Production placement in Harbor. The inspector follows authorized project and placement identities from the existing graph. It retains the selected service when an environment has no placement and keeps historical heartbeat navigation separate. The browser exercised keyboard focus, reload, Back and Forward, a failed read and retry, cross-organization denial and a 320px Harbor layout with zero inspection writes. [Screenshots and test evidence](../reviews/operations-inspector/README.md#signed-in-implementation-evidence) · [Draft #97](https://github.com/valence-works/packboat/pull/97) · [Open design issue #64](https://github.com/valence-works/packboat/issues/64)

## Sparse profile settings · 3 December 2026

[Issue #77](https://github.com/valence-works/packboat/issues/77) uses the reviewed [Build Plan editor #73](https://github.com/valence-works/packboat/pull/73). A signed-in developer enabled published Elsa Jint 4.0.24-preview with the keyboard, skipped optional tuning and built the reviewed profile with stock-host verification offline. Reset removed the property in a fresh reviewed plan. A native CShells 0.0.31 witness loaded the archive's assembly, observed initialized defaults and evaluated JavaScript to `42`.

The plan preserves explicit false, zero, empty and permitted null values. Guided edits and reset preserve the exact digits of existing numeric settings elsewhere in the draft. Review rejects confirmed missing inputs, incompatible values and declared runtime inputs in build JSON. The witness observed that CShells 0.0.31 retained the native initializer for an explicit JSON null. [Implementation PR #96](https://github.com/valence-works/packboat/pull/96) · [Signed-in evidence and receipts](../reviews/profile-settings/README.md) · [Upstream metadata #6](https://github.com/elsa-workflows/elsa-specifications/issues/6)

The #77 explicit-null conformance check distinguishes a reviewed JSON null from an omitted property after reset. The pinned Elsa host binds both to the same inherited timeout. The Capability Standard draft is the baseline for this case. [Explicit-null conformance](../reviews/profile-settings/README.md#explicit-null-conformance)

## Stock Elsa Essentials in two disposable placements · 4 December 2026

A signed-in Packboat owner reviewed a second deployment of the same logical Elsa Essentials service in Staging. Its placement had a separate reviewed target, launch slot and persistent volume. Development retained its original organization Berth, volume and completed execution. Both placements became ready on the same pinned `linux/arm64` manifest. Staging completed the workflow after publishing content identical to Development. Each endpoint rejected the other's execution IDs. Staging reopened its execution after restart and again after a reviewed replacement using its own retained volume. Development then completed another invocation without losing its earlier history. This local qualification used one Docker engine and the stock Development process configuration for both placements. [Placement contract and sign-in evidence](../reviews/essentials-development/placement-contract.md) · [Exact receipt](../reviews/essentials-development/placement-promotion-receipt.json) · [Open qualification #55](https://github.com/valence-works/packboat/issues/55)

## Recover a Kuma dashboard save

**Uptime Kuma · 2.5.13** is a second versioned monitoring component for controlled Docker. Review the route in Packboat, create the specified check in Kuma’s dashboard, and verify it to record the provider ID. Reopen the execution to verify an already-saved check after losing the dashboard response. [Owner decision and setup](decisions/0004-connected-monitoring.md#uptime-kuma-dashboard-setup) · [Signed-in Docker proof](../../tests/monitoring-kuma.mjs) · [Implementation PR #93](https://github.com/valence-works/packboat/pull/93)

## Independent releases with a shared Aster capability

Beacon Dispatch and Linden Suppliers shared **29 package IDs and versions**. The four application builds carried the same Aster.Core archive and loaded the same assembly. Beacon published a driver handover through direct activation. Linden published its checklist through two finished Elsa workflows. [Architecture review](decisions/0007-two-business-portals.md) · [Implementation PR #91](https://github.com/valence-works/packboat/pull/91)

On Azure staging, each portal reopened its own record after an independent upgrade. While Beacon moved to Release 2, Linden continued serving its original revision and data. Its later upgrade left Beacon's revision and active handover intact. The pilot used two dedicated databases and both portals refused each other's write credentials. [Staging screenshots and release evidence](../reviews/two-business-portals/README.md#azure-staging-releases) · [Exact package sets and runtime hashes](../reviews/two-business-portals/staging.json)

## Owner restoration and relay repair

The owner approved closing the two monitoring gaps reviewed at `664c557` before adding another component. A restored Owner can review and approve continued monitoring on the original execution. A placement change between relay stop, restart and receipt publication suspends the connection and retains the original history. [Operator decision and behavior](decisions/0004-connected-monitoring.md#renew-approval-and-recheck-placement-during-repair)

The [signed-in Docker scenario](../../tests/monitoring-authority.mjs) holds real provider responses while another owner changes membership or the operator reassigns the placement. Each database lane produces `monitoring-authority-and-placement.json` with the execution and container IDs, completed receipts, retained sample and replacement access counts. The full scenario keeps the previously reviewed project container running while the placement moves to a separately launched HTTP request counter listening on the same port and route. The focused same-slot scenario replaces the container in its original Berth. [Implementation PR](https://github.com/valence-works/packboat/pull/89) · [SQLite and SQL Server qualification](https://github.com/valence-works/packboat/actions/runs/46986003487)

## Orchard outage severity and dependency impact · 2 December 2026

[PR #88](https://github.com/valence-works/packboat/pull/88) shipped as [`7e6922df`](https://github.com/valence-works/packboat/commit/7e6922dfa9d3c65abd77a32387ee448f8b0e8577). A signed-in staging owner selected heartbeat #6 in Harbor and followed it through Workbench and the Business map. All three showed **Orchard Critical**, **Kuma reporting**, **HTTP dependency degraded** and **PostgreSQL unknown** at 22:04:54.303 UTC. The prior planned stop retained its own assessment. Heartbeat #7 and an independent title check verified Blog recovery on the same container. [Architecture review](decisions/0006-observed-severity-and-impact.md) · [Open the selected heartbeat on staging](https://nuplane-staging-portal.wittycoast-135561b3.westeurope.azurecontainerapps.io/?view=harbor-connected-services&organization=69ba51e9-d39d-4fec-97df-5a446edf79bc&project=bb8228fe-cdf8-416d-b42c-5ac81b096ea2&observation=cadd4fc6-9538-4dd7-b4bf-905bf9b62fb4&service=orchard&heartbeat=6)

The outage ran on controlled Docker. Azure staging served the recorded observations. Both Linux database suites passed and inspection generated zero API writes. The portal served all staging traffic. The worker and the existing Hello service retained their revisions. [Staging screenshots for all three views](../reviews/orchard-severity/README.md#signed-in-staging-review) · [Release and event receipt](../reviews/orchard-severity/staging.json) · [Qualification](https://github.com/valence-works/packboat/actions/runs/46983730596)

## Orchard, PostgreSQL and Uptime Kuma in three views · 2 December 2026

A real controlled Docker run installed the Orchard Blog on PostgreSQL. Stopping Orchard produced Kuma’s Down heartbeat. Replacing the application and database reopened the same site and all 16 tables. After replacing Kuma, its SQLite volume still held the earlier heartbeat rows. All three original containers and their replacements were identified individually. [Original observation](../reviews/connected-services/observation.json) · [Upstream Kuma dashboard](../reviews/connected-services/kuma-recovered.jpg) · [Architecture review](decisions/0005-connected-service-observations.md)

[PR #86](https://github.com/valence-works/packboat/pull/86) shipped as [`44227a78`](https://github.com/valence-works/packboat/commit/44227a7810a96b723f5319d2dc5845c40d2f4bff). A staging owner saved this run and opened it from Harbor, Workbench Releases and the Business map. Switching views preserved the run, service and UTC timeline. The endpoint returned the exact recorded identities and rows. Both portal database suites passed and the signed-in check issued zero inspection writes. The recorded Docker services had already been cleaned up. The staging Hello service remained on its prior revision and returned HTTP 200. [Review the three staging screenshots and receipts](../reviews/connected-services/README.md#signed-in-staging-review) · [Qualification](https://github.com/valence-works/packboat/actions/runs/46974092860)

## Reconnect monitoring after an application restart · 2 December 2026

The owner approved automatic reconnection for the original application container and its reviewed HTTP route. On controlled Docker, the worker restored the same relay after a restart. Its original monitor kept running, its stored sample survived, and the five completed deployment receipts kept their identities. Replacing the application suspended the old binding. The operator could review the new container before provisioning anything. Version 1 approvals retain their original scope.

[Implementation and exact revision](../reviews/connected-monitoring/architecture-review.md) · [Rendered review, failure, recovery and replacement](../reviews/connected-monitoring/README.md) · [Real Orchard, PostgreSQL and Kuma](../reviews/connected-monitoring/applications/README.md)

## HTTP binding recovery and staging rollout · 2 December 2026

A signed-in owner reopened a failed monitoring deployment from **Open monitoring deployments** and retried its HTTP binding. Docker recorded **one monitor creation, zero monitor restarts and one relay creation**. The existing monitor kept its first HTTP 503 sample and later reported HTTP 200. The worker also recovered a lost relay acknowledgement without issuing a second create. [Architecture review](decisions/0004-connected-monitoring.md#approval-and-recovery-review) · [Failure and recovery screenshots with receipts](../reviews/connected-monitoring/recovery/README.md)

[PR #84](https://github.com/valence-works/packboat/pull/84) shipped as [`880a3310`](https://github.com/valence-works/packboat/commit/880a331020c89b3213c4f47b4382c5a85d81088d). [SQLite and SQL Server qualification](https://github.com/valence-works/packboat/actions/runs/46965654885) exercised recovery on controlled Docker. On Azure staging, the new portal and worker reached Healthy. The portal served all traffic. The signed-in staging check confirmed the Docker target requirement, reopened the existing preview and exercised the existing Hello service’s declared route, which returned HTTP 200. [Staging screenshots and release observations](../reviews/connected-monitoring/recovery/README.md#what-ran-on-azure-staging)

## Reopening an interrupted monitoring deployment · 2 December 2026

An organization member can find approved, unfinished executions in **Open monitoring deployments** on the Workbench and Harbor monitoring entry pages. The list reads the database even while the target is unreachable. The receipt identifies the application, selected route and recorded result of each action. Only the owner who approved the execution can reconcile a failed or unacknowledged action. Completed monitoring placements remain discoverable in the Business map. [Architecture review](decisions/0004-connected-monitoring.md#approval-and-recovery-review) · [Approved journal API](../../src/Portal/MonitoringEndpoints.cs) · [Operator journey](../../tests/connected-monitoring.mjs)

## Connected monitoring on local Docker · 2 December 2026

From a placement in the Business map, select **Add monitoring to this application**. Select the running local deployment, template and route, then choose **Review deployment**. Approval starts a durable execution. The receipt links back to the resulting configured relationship.

The [decision](decisions/0004-connected-monitoring.md) records the approved network boundary and [interaction design](../reviews/connected-monitoring/interaction-review.png). [Application qualification](../reviews/connected-monitoring/applications/README.md) demonstrates real Orchard to PostgreSQL communication and retained Uptime Kuma history after replacement. Local HTTP monitoring and upstream Kuma setup have different configuration contracts. Hosted multi-resource deployment is outside this increment. The Build Plan design in [#72](https://github.com/valence-works/packboat/issues/72) retains priority over [#64](https://github.com/valence-works/packboat/issues/64).

## Task-first Build Plan · 2 December 2026

The owner approved stable-only discovery for new searches, preservation of existing prerelease pins and four independently navigable composition sections. The Build plan now exposes Add packages directly in its header, opens discovery in one click, and keeps its project tab active during composition. [#72](https://github.com/valence-works/packboat/issues/72) implements those choices in Workbench and the Supply Depot entry. The broader [#64](https://github.com/valence-works/packboat/issues/64) remains separate.

The signed-in browser selected Hello 0.1.0 while its source offered 0.1.3, retained Acme.Decisions 1.0.0-preview after switching back to stable-only, configured the demo shell, recovered from a failed resolution, and reviewed the resolved manifest. The existing runner verified the image offline. A separate local-registry publication was pulled by digest and served the configured greeting at `/demo/hello`. [Before and after, build receipts and qualification scope](../reviews/build-plan/implementation.md) · [Approved design](../reviews/build-plan/README.md)

The integrated browser scenario also verifies direct entry from Build plan, a delayed review response after a newer configuration edit, recovery of that edit after reload, and preservation of a compatible quoted integer in the reviewed manifest. Both Linux database lanes passed on `2d8c52e`; the subsequent reconciliation changes only documentation. [Qualification](https://github.com/valence-works/packboat/actions/runs/46993461070)

## HTTP monitoring change preview · 2 December 2026

**Journey.** From Workbench → Releases or the Harbor map, open **Preview monitoring**, choose an environment and application, then select **Preview changes**. The Business map can also open a draft for its selected placement. Workbench lists the ordered changes. Harbor lets you select the same application, monitor, HTTP connection and proposed storage in a construction study. Switching surfaces and reopening the review preserve the selections and plan fingerprint. A changed source requires an explicit refresh.

**Architecture.** The [review at `b2cca6a`](decisions/0003-deployment-change-preview.md) traces which placement, approval and template evidence can be reused. The [server projection](../../src/Portal/HttpMonitoringPreviewV1.cs) resolves a single authorized snapshot. Both surfaces display the endpoint, artifact and storage requirements that still need verification. Choosing an existing monitor preserves its storage. The next decision is how to authorize and recover individual confirmed actions in [#50](https://github.com/valence-works/packboat/issues/50). [API checks](../../tests/deployment-preview-api.mjs) · [Signed-in browser scenario](../../tests/deployment-preview-browser.mjs)

**Staging review.** [PR #74](https://github.com/valence-works/packboat/pull/74) shipped in [`c07958f3`](https://github.com/valence-works/packboat/commit/c07958f3e1a5add211f96f46afb3bcf154ac2962). The portal revision was healthy and served 100% of staging traffic. A signed-in owner reviewed adding HTTP monitoring to **Hello service** in **Harbor staging**. Both views reopened the same plan. Selecting the application, proposed monitor and connection opened their respective inspector steps. Across review and navigation, the browser made zero API writes. Before and after the review, the saved placements, registration, deployment history and observed application revision matched. The existing application's declared route returned HTTP 200.

**Qualification.** Both Linux AMD64 database lanes passed the [implementation PR on GitHub Actions](https://github.com/valence-works/packboat/actions/runs/46955514751). The reviewed head and merged release have identical Git trees. Full SQLite and SQL Server scenarios also passed in independent local checkouts of the reviewed head, including explicit refresh after a source revision changes, a detached monitor and cross-organization denial. [Resulting-main run](https://github.com/valence-works/packboat/actions/runs/46957567641)

**Review the screens.** In Harbor, select the dashed monitor or its connection. In Workbench, find what must happen before the monitor can check the application and what happens to its saved history on replacement. These captures show the running staging portal. [Compact Harbor capture](../reviews/handcrafted-portal/monitoring-preview-compact-harbor.jpg) · [API contract](../api/connected-system.md#review-adding-an-http-monitor)

![Harbor staging with Hello service, a proposed monitor and retained storage, and the change inspector](../reviews/handcrafted-portal/monitoring-preview-harbor.jpg)

![The same change in Workbench with ordered actions, storage retention, credential policy and outstanding requirements](../reviews/handcrafted-portal/monitoring-preview-workbench.jpg)

## Previous staging release · 2 December 2026

**Running revision.** Staging serves [`d7a8f85`](https://github.com/valence-works/packboat/commit/d7a8f85f1558b1969edfab4f05a86adde83c52dc), including the environment and service map, resource registration, package library and profile composer, and [the Berth completion fix](https://github.com/valence-works/packboat/pull/70). The portal and worker reached Healthy, and the portal received all staging traffic.

**Verification.** Both full database suites passed in separate clean checkouts of the staged commit. They exercised a populated database upgrade, real Docker and standalone builds, owner and developer access, hosted recovery, multi-package composition, registration and read-only map navigation. The [real Docker lifecycle regression](../../tests/berth-lifecycle.mjs) checked the transition from in-progress pull to immediately controllable container. The independent [native AMD64 capability job](https://github.com/valence-works/packboat/actions/runs/46939805625) verified Aster in two images.

**What survived the release.** A signed-in owner reopened the same Hello service across Harbor staging and Release rehearsal. The saved service, environments, placements, registration receipt and hosted operation all retained their IDs from the earlier P0 release. The rehearsal placement still had no deployment. The hosted application's declared route returned HTTP 200 on the same Azure revision. [Business map and registration screenshots from the controlled browser journey](../reviews/handcrafted-portal/README.md#connected-harbor-business-map)

**Next review.** [#50](https://github.com/valence-works/packboat/issues/50) is ready for the first reviewed multi-resource change set. [#51](https://github.com/valence-works/packboat/issues/51) carries the connected deployment and recovery acceptance criteria. The [cross-host evidence](../cross-host-capability.md) establishes the compatibility boundary for #54. [Start a repository-based architecture review](README.md#start-the-next-architecture-review)

## Stock Elsa Essentials readiness in Development · 4 December 2026

On the pinned ARM64 image, a signed-in owner observed `Degraded` while the disposable volume’s SQLite path was unavailable. The native endpoint returned HTTP 503 with the `default` shell inactive. Restoring that path brought the same container to native HTTP 200 and Packboat `Healthy`. The owner reopened the prior version and execution from the retained volume. [Signed-in capture and native receipt](../reviews/essentials-development/README.md#controlled-warming-up-and-recovery) · [Development PR #101](https://github.com/valence-works/packboat/pull/101)

## Local Berth completion · 2 December 2026

A [first-slice run on e857220](https://github.com/valence-works/packboat/actions/runs/46937459655/job/143662702250) saw HTTP 409 when stopping a protected fixture after observing it running. A separate controlled check on `d857adb` showed that a queued reader could see completion before the runner released its placement lock. The runner now commits the outcome and releases the placement together. The Docker regression holds a protected pull open, checks that early stop is rejected, then stops the container on its first recorded running state. The original CI log omitted the container's exit state. [Lifecycle regression](../../tests/berth-lifecycle.mjs) · [Runner](../../src/Runner/LocalBerths.cs)

## Independent host capability · 2 December 2026

[The first P1 host proof #68](https://github.com/valence-works/packboat/pull/68) built two separate images through Packboat and compared the package hashes in both plans with the assemblies serving requests. A custom CShells host and an Elsa 3.9 workflow host activated separate versions of the same logical resource ID under two tenants. Both retained their active data after container replacement. This qualifies the shared Aster.Core prototype for these two host configurations. The two-business-portal pilot remains open. [Source, image IDs and runtime receipt](../cross-host-capability.md) · [Host decision](decisions/0001-independent-hosts.md) · [Pilot #54](https://github.com/valence-works/packboat/issues/54)

## Image profile composition · 2 December 2026

Supply Depot and Workbench share the profile editor. Search authorized sources, select exact package versions, enable features per shell, and review one immutable plan. The project keeps its reviewed profile across one-off package builds. The runner hashes every direct archive and exports the resolved inputs for offline builds. [Editor screenshot](../reviews/handcrafted-portal/profile-composer.png) · [Profile editor](../../src/Web/src/builds/ProfileEditor.tsx) · [Plan inputs](../../src/Runner/ImageOperations.cs) · [Authenticated browser scenario](../../tests/profile-composition.mjs)

## Connected Harbor foundations · 2 December 2026

**Release scope.** From the [previous hosted baseline](https://github.com/valence-works/packboat/commit/c5f6a31e9862f3086c762b4ed9825b1097c7f099) to [release `7079166`](https://github.com/valence-works/packboat/commit/7079166fd8713ffafb081115c1667a06ad453069), the implementation delivered the six P0 issues under [The Connected Harbor](https://github.com/valence-works/packboat/milestone/2).

| Capability | What a reviewer can verify |
| --- | --- |
| [Logical services and environments #57](https://github.com/valence-works/packboat/pull/57) · [Business map #58](https://github.com/valence-works/packboat/pull/58) | A service keeps its identity across environments. A placement can reference an exact successful deployment. The map follows the API's configured relationships. Historical receipts, live observations and browser-local islands each retain their own meaning. [Signed-in screenshots](../reviews/handcrafted-portal/README.md#connected-harbor-business-map) · [API](../api/connected-system.md) |
| [Template contract #59](https://github.com/valence-works/packboat/pull/59) | The Portal and runner share immutable versioned declarations. Orchard's reviewed artifact, readiness and volume behavior survive the change. The authenticated API serves the original manifest so a reviewer can reproduce its fingerprint. [Contract](../deployment-template-contract.md) · [Native Linux qualification](https://github.com/valence-works/packboat/actions/runs/46933842943) |
| [Protected distribution #60](https://github.com/valence-works/packboat/pull/60) | A real local registry accepted a known image from its scoped publisher. A separately authorized reader retrieved byte-identical content by digest. Anonymous access and out-of-scope writes were denied. [Reproduce the proof](../protected-distribution.md) |
| [Existing-resource registration #61](https://github.com/valence-works/packboat/pull/61) | An owner can review an authorized Container App and save a local registration. The provider adapter preserves verified app identity if the runtime revision cannot be read. The fixture proves stopped-app registration, stale-review rejection, revoked access, and zero provider mutations. [Screenshots](../reviews/handcrafted-portal/README.md#register-an-existing-container-app) · [Provider checks](../../tests/HostedBerthChecks/Program.cs) |
| [Host compatibility and repository review #56](https://github.com/valence-works/packboat/pull/56) | Elsa and independently composed hosts can select compatible capabilities. Aster's core and its optional Elsa adapter have distinct dependency contracts. [Pinned source audit](decisions/0001-independent-hosts.md) · [Start a product or architecture review](README.md) |

**Qualified release.** SQLite and SQL Server passed on `7079166` in GitHub Actions and in separate clean local checkouts. The hosted Linux AMD64 lane exercised the native Orchard lifecycle. The local ARM64 lane exercised platform, storage and ownership checks. The regression suites also covered populated database upgrades, tenant isolation, stale actions, Docker lifecycle, runner builds and deep links. [Exact-release CI and test artifacts](https://github.com/valence-works/packboat/actions/runs/46934043722)

**Azure staging.** The worker and portal reached Healthy on that release, and the portal took 100% of staging traffic. In a signed-in session an owner saved one Hello service in two environments. Harbor staging linked to a completed deployment and Release rehearsal had no recorded deployment. The owner reopened both map selections, followed the hosted operation, received HTTP 200 from its declared application route, and reviewed and confirmed local registration of the authorized Container App. Refresh preserved the registration. The observed revision and deployment journal matched the pre-registration values. This used the existing staging installation and workload. The public gallery uses local fixture data so reviewers can see the same UI without access to the staging tenant.

**Next deployment slice.** [#50](https://github.com/valence-works/packboat/issues/50) can now use a saved environment, service and versioned template to preview a dependency change. The Harbor construction preview and conventional inspector must describe the same ordered actions. Review first with zero provider writes, then confirm and reconnect after a partial failure without repeating successful work. [#51](https://github.com/valence-works/packboat/issues/51) will qualify the networking, persistent data and real service bindings. That connected deployment and its recovery remain milestone acceptance work.

## Workbench package library · 2 December 2026

Each stored version shows its NuGet title and description in [PR #62](https://github.com/valence-works/packboat/pull/62), integrated with `7079166`. Expand **Technical details** for the exact package ID, source and SHA-512 checksum. Previously registered versions recover display metadata from their stored archive on first library access. A signed-in local browser exercised uploaded and feed packages, title fallback, metadata recovery and plan selection on SQLite and SQL Server. [Package library screenshot](../reviews/handcrafted-portal/package-library.png) · [Browser regression](../../tests/slice.mjs)

## Business map and service configuration · implementation review

- **Baseline and scope.** [Identity API #57](https://github.com/valence-works/packboat/pull/57) is on `main`. [Map and owner configuration #58](https://github.com/valence-works/packboat/pull/58) implements [#45](https://github.com/valence-works/packboat/issues/45).
- **Verified behavior.** The signed-in SQLite browser journey read server-issued typed relationships, navigated from a service and its environment to an exact project, showed a recorded deployment to its owner, and retained selection across views and reload. The same flow checked cross-organization denial and a 320px layout. The owner created and renamed identities, recovered a stale revision, saved a placement and explicitly detached it. [Screenshots](../reviews/handcrafted-portal/README.md#connected-harbor-business-map) · [API](../api/connected-system.md) · [Browser checks](../../tests/business-map.mjs)
- **Owner review and next step.** Compare the service placement screenshot with the project dependency screenshot. One records what an owner assigned to an environment. The other shows where a project gets packages and publishes images. The remaining milestone proof is the live connected-services journey, including failure and recovery.

## Connected Harbor reconciliation · 2 December 2026

| Review field | Evidence |
| --- | --- |
| Baseline and active work | `main` at [`c5f6a31`](https://github.com/valence-works/packboat/commit/c5f6a31e9862f3086c762b4ed9825b1097c7f099). The collaboration and compatibility audit is in [PR #56](https://github.com/valence-works/packboat/pull/56) (`codex/packboat-discovery-review`). [Milestone](https://github.com/valence-works/packboat/milestone/2) |
| Approved scope | Persist environments and logical services, show explicit configured relationships, then introduce reusable contracts. Independent hosts share a small composition boundary. [Roadmap and acceptance](roadmap.md) · [Decisions](decisions/README.md) |
| Delivered and verified at baseline | The first milestone, external OCI, Orchard local storage, registry facility, initial topology and hosted publication trace are evidenced in the roadmap. #43 is merged. SQLite and SQL Server passed on the resulting commit. An authorized staging project built `Acme.Hello 0.1.1`, deployed digest `sha256:c9fb606af7b0…`, opened `/demo/hello` with HTTP 200 and followed the publication to its reviewed manifest. A fresh signed-in browser reopened the same operation. [Main CI](https://github.com/valence-works/packboat/actions/runs/46879431317) · [Epic delivery record](https://github.com/valence-works/packboat/issues/15) · [Implementation screenshots](../reviews/handcrafted-portal/README.md) |
| Changes since the earlier brief | The roadmap retains the first milestone and adds explicit independent-product boundaries, compatibility discovery and a two-host proof before a two-portal pilot. A source audit found an independent Aster core and an Elsa adapter with a 3.x compatibility range. [Host audit](decisions/0001-independent-hosts.md) |
| Remaining and in progress | Durable identities [#44](https://github.com/valence-works/packboat/issues/44), conventional map [#45](https://github.com/valence-works/packboat/issues/45) and reusable template [#46](https://github.com/valence-works/packboat/issues/46) are implementation workstreams. Protected distribution and resource adoption are separate proofs. Historical layout, controlled topology and a passing provider fixture do not establish these outcomes. |
| Open decisions | The commercial pilot requires a compatible host pair and explicit customer boundaries. Review new provider ownership, writable application design and future catalog formats when a concrete use case requires them. |
| Recommended next slice | Verify a service in two environments and follow a real assigned dependency in the conventional map. Show a fresh session, scoped reads, stale configuration handling and round trips to both existing views. |

**Owner review.** Follow the roadmap's hosted PR to the API, read the [two perspectives in the Blueprint study](../discovery/logical-blueprint.md), then review the differences between a recorded placement and a live observation in decision 0002. For the next review, use [the repository review loop](README.md) and the precise head of the implementation PR.
