# Task-first workspace navigation (#64)

An operator arriving signed in should be able to open a project, inspect an environment, or review a deployment without visiting a scene or creating a local preview island. A returning operator needs the same build, publication, deployment, environment selection or recorded observation when following a saved link.

The organization home opens **Projects**. From there, the workspace rail opens the project directory, packages, deployments and environments. A project opens its **Build plan**, with project tabs for Builds, Candidates, Build and publish, and Releases. The release workflow keeps its existing inputs, receipts and action gates and uses compact controls with literal labels. Business map and its dependency inspector remain available for operational inspection. The interactive World and Harbor are no longer available from the signed-in portal. Business map and the recorded-services inspector remain conventional, read-only surfaces.

Old World and Harbor URLs replace the current history entry with the corresponding conventional task. An exact historic publication, launch, reviewed monitoring execution or recorded observation retains its original identity and is resolved by existing authorization and read contracts. The shell's brand, organization breadcrumb, and selector lead to Projects without inherited project/scene selection. The old `environment` value used by World stays separate from the configured environment selection used by the operations inspector. The same authorization and unavailable states apply; visiting or leaving a view never confirms a build or deployment.

## Destinations and compatibility

| Task | Where it opens now | Preserved context |
| --- | --- | --- |
| Sign in, click the brand or organization breadcrumb, or switch organizations | **Projects** | The chosen organization; old project and preview-island selection are cleared on an explicit return home |
| Select an environment | **Environments** and its dependency inspector | The configured environment and resource selection; reload and Back/Forward restore them |
| Review a stock template or an existing OCI image | **Deployments**, in the main content area | The template, target, resolved image and existing review/confirmation rules; runtime history restores an exact launch |
| Review a published image or hosted deployment | **Candidates**, **Releases** and the **Hosted deployment** receipt | The publication ID and exact digest, or the exact hosted operation ID; the existing owner gate and review ticket still apply |
| Use an old World, Harbor or recorded-observation link | The corresponding project, resource or read-only receipt | Project, registry, exact publication/digest, launch, monitoring execution or recorded heartbeat. Layout-only links open the owning project or project directory without treating cosmetic values as real resources |
| Open the former sample catalog or a registry record | **Applications**, the selected project's **Package library**, or **Container registries** | The project or the selected registry ID; the sample recipe is no longer an operational destination |

The asset kit and dated Harbor evidence are unchanged. Only the artwork and historical evidence remain; there is no entry into the simulation. The conventional pages reuse existing authorization, graph, runtime and provider contracts; there are no new endpoints, migrations or deployment behavior.

## Signed-in implementation evidence

The disposable SQLite, Keycloak and Docker fixture used a fresh sign-in at the root and exercised the journey at desktop and 320 px: open the project, reload Build and publish, inspect a saved Staging environment, return via the organization breadcrumb, and restore the selection with browser history. The fixture also switched organizations, resolved old World and Harbor routes without rendering the scene, followed an exact registry link, and verified that a member without build authority still cannot review a registry image.

| Screen | 1440 px | 320 px |
| --- | --- | --- |
| Projects after sign-in | [Desktop](projects-desktop.png) | [Narrow](projects-mobile.png) |
| Project build and publish controls | [Desktop](build-and-publish-desktop.png) | [Narrow](build-and-publish-mobile.png) |
| Staging in the environment inspector | [Desktop](environments-desktop.png) | [Narrow](environments-mobile.png) |
| Stock Elsa Essentials deployment review | [Desktop](stock-review-desktop.png) | [Narrow](stock-review-mobile.png) |
| Existing registry image with resolved digest | [Desktop](registry-review-desktop.png) | [Narrow](registry-review-mobile.png) |

[Run receipt](receipt.json). The focused test did not submit a deployment; the template and registry review requests resolved inputs for confirmation. Run it with `npm --prefix src/Web run test:e2e -- Sqlite --workspace-navigation` after the normal .NET and web build. The complete First slice runs the ordinary journey plus the existing approval, deployment, legacy bookmark and recovery regressions.

## Signed-in staging verification

On 6 December 2026, the portal revision `nuplane-staging-portal--packboat-1cb719214021` served commit `1cb719214021b2fc552304dd0577225be9110cca`. The served JavaScript and CSS matched the release hashes. The browser check used an isolated Developer account with build and publish permissions disabled. Each viewport started signed out, opened **Projects** immediately after signing in at the root and confirmed that signing out cleared the portal session. Mobile used Chrome touch emulation at 320 px. The account name and registry address are masked in the captures. [Release commit](https://github.com/valence-works/packboat/commit/1cb719214021b2fc552304dd0577225be9110cca)

| Staging check | Result | Desktop, 1440 px | Mobile, 320 px |
| --- | --- | --- | --- |
| Fresh sign-in at the root | **Projects** opened with the authorized `hello-host` project | [Screenshot](staging/desktop-projects.png) | [Screenshot](staging/mobile-projects.png) |
| Project and environment navigation | **Environments** opened and the organization breadcrumb returned to **Projects** | [Screenshot](staging/desktop-environments.png) | [Screenshot](staging/mobile-environments.png) |
| Harbor workshop bookmark | **Build plan** kept the original project | [Screenshot](staging/desktop-build-plan.png) | [Screenshot](staging/mobile-build-plan.png) |
| Harbor supply bookmark | **Package library** kept the original project | [Screenshot](staging/desktop-packages.png) | [Screenshot](staging/mobile-packages.png) |
| Harbor yard bookmark | **Published images** kept the original project | [Screenshot](staging/desktop-published-images.png) | [Screenshot](staging/mobile-published-images.png) |
| Harbor berth bookmark | **Local runtime** opened **History** for the same project and restored it after reload and Back | [Screenshot](staging/desktop-runtime-history.png) | [Screenshot](staging/mobile-runtime-history.png) |

An old World bookmark also opened **Projects**. Navigation made zero API writes. The fixture has zero configured environments, and the staging runtime target reported **Target unavailable**. The browser verified the destination and selected history tab. The disposable browser fixture covers restoring a configured environment. The first-slice browser suite exercises existing launch records. [Staging check receipt](staging/receipt.json) · [Open #64](https://github.com/valence-works/packboat/issues/64)
