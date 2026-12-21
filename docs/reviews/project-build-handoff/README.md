# Packboat journey review

Baseline `dc07cdafb2699b9f0569911ea8266d9c34c5840b`, 21 December 2026. A synthetic owner and developer signed in to the local portal with its own Keycloak and SQLite database. The review uses [desktop and 320 px task-first acceptance](../task-first-workspace/README.md), [guided project onboarding](../project-onboarding/README.md) and the [capability-first journey](https://github.com/valence-works/packboat/issues/76) as references.

| User goal | What the local walkthrough shows |
| --- | --- |
| Sign in, find or return to a project | Fresh sign-in lands on the Projects directory. The directory shows a project name and the latest build or its empty state. A saved custom project's next action competes with New project. |
| Use an existing image | New project offers a direct registry-image path and a catalog for stock templates. With an unavailable Docker runner the registry path explains the target prerequisite. A stock template can be inspected but cannot be reviewed on the unavailable target. |
| Build a custom image | Save a name, choose a base image, add packages, select capabilities and review the manifest. The editor keeps package discovery, features, configuration and the manifest separately addressable. A new draft shows the Add packages button alongside a base-image prerequisite. |
| Choose shared connections and configure only when needed | Project settings provide shared feed and registry selectors. The empty plan renders Features and Configuration before the operator has selected a package. Capability defaults, consumer-specific bindings and validation remain the scope of [#76](https://github.com/valence-works/packboat/issues/76) and [#77](https://github.com/valence-works/packboat/issues/77). |
| Review and build, then find outputs | Build plan, Builds, Candidates, Build and publish, and Releases all appear in the project navigation. Clicking through a draft reveals separate empty screens. Releases shows monitoring and Candidates links alongside its missing-destination message. The earlier signed-in qualification covers a populated build and publication. [Onboarding receipt](../project-onboarding/README.md) |
| Deploy and understand what is running | Environments shows no configured environments in this fixture and Deployments reports its unavailable target. The optional Business map shows the project's selection and connection headings. The monitoring preview explains that it needs a saved environment. This run observed the unavailable state. Previous controlled runs cover reviewed confirmation, receipts, and successful recovery. [Deployment](../workbench-placement-deployment/README.md) · [Recovery](../connected-monitoring/recovery/README.md) |
| Manage access | Organization access shows members and pending invitations, with a separate invitation action for owners. The local operator created the fixture and the owner accepted the invitation before reaching Projects. |

The intended image handoff has two entries. A user can bring an existing OCI image and have Packboat resolve it to a compatible digest, or build a custom image via headless Rivetline. A verified digest and available build provenance lead into the same Packboat deployment review with explicit target, runtime configuration and rollback information. The current custom Build plan uses Packboat's existing builder. Convergence on the shared review is product direction. The current walkthrough verifies the individual existing entry points.

## First increment

An organization owner who has just saved a custom project should see one next action. The existing project page can state the one prerequisite blocking review. The owner chooses a base image in existing project settings, then returns directly to that project's Build plan to add packages. Owners can still choose packages before setting a base image. A developer who cannot edit organization resources can still see the prerequisite and who can resolve it.

A separate setup sequence would require new progress and routing rules for a single remaining prerequisite. The existing saved-project confirmation and Build plan already represent those two states. Use those surfaces with one primary action each, preserve the project URL through configuration and retain the Projects directory for returning to other work. Cancel returns to the originating Build plan, and a failed save stays on the form with its error and inputs. The project still saves without a destination. Publication retains its separate reviewed return path.

Acceptance uses real signed-in browser sessions. Start at Projects, save a named draft, find the promoted Build plan link, cancel or complete base-image setup, and enter package discovery. Verify reload, keyboard focus, 320 px reflow, no writes from navigation and no change to the stock-image or existing-image entry points. Inspect limited permissions through the ordinary developer UI.

## Signed-in local verification

| Point in the journey | Desktop Chrome, 1440 px | Chrome touch emulation, 320 px |
| --- | --- | --- |
| Before the change | [Save confirmation](screens/baseline-desktop-saved.png) | [Build plan](screens/baseline-mobile-plan.png) |
| Project saved | [Open build plan focused](screens/desktop-saved.png) | [Open build plan focused](screens/mobile-saved.png) |
| Base image required | [Choose a base image](screens/desktop-choose-base.png) | [Choose a base image](screens/mobile-choose-base.png) |
| Settings saved | [Back at Add packages](screens/desktop-add-packages.png) | [Back at Add packages](screens/mobile-add-packages.png) |

Both sessions started signed out, opened Projects, saved a custom draft, cancelled and reopened base-image setup, then saved a base image and opened package discovery. They checked keyboard focus, reload, Back and Forward, no horizontal overflow and zero writes while navigating. A separate Developer session confirmed that it could see the prerequisite and open package discovery. On desktop, an intercepted HTTP 409 tested form recovery before the genuine SQLite save. [Developer view](screens/desktop-developer.png) · [Browser receipt](receipt.json)

A separate signed-in read-only run opened old World and Harbor bookmarks at both widths. The World bookmark opened Projects. The workshop, supply, yard and berth bookmarks mapped to Build plan, Packages, Published images and Local runtime for the same project. Runtime History survived reload. The browser made zero API writes.

The repository's focused `test:e2e -- Sqlite --project-onboarding` scenario ran with disposable Keycloak, registry, SQLite and Docker. It checked stock template review, resumed a destination-free draft after sign-out, built an image, authorized publication of the same candidate, and reused connections in a second project. The two-provider GitHub checks and independent review remain delivery gates for this candidate.
