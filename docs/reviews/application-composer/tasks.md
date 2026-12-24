# Applications by task

A designer needs to save a reusable application. A deployment manager needs to run a specific version with local inputs. An operator needs to find the right running copy and its health. These tasks share an application identity even when a design and its running versions have diverged.

## Journey and layout

    Applications
    Design                 Deploy                   Operate
    Start a composition    Choose a saved version    Check status by target
    Reopen a version       Image or requirements     Inspect one deployment
                           Supply local inputs       Follow the source version
                           Review → Confirm          Manage shared inputs

Use three bookmarkable views and keep the existing detail URLs. A single combined overview obscured the user's next step and automatically opened the first running diagram. Show just the requested task. Keep the quick image shortcut in Design, plus a direct route from each version to deployment. The existing editor supports combined authoring and review. A dedicated deployment form reuses the same version, assignment, target and review code with the design held fixed. Back from review keeps transient inputs in memory. Changing target clears assignments. Explicit confirmation is required for launch or removal. Keep version history and technical details available on demand.

New workspaces start with design and a direct image shortcut. Show missing sources, unavailable targets, denied access, an empty operation list and loading or retry states in context. A viewer lands on Operate without mutation controls. A placement is a configured destination and has no inferred health. No application is selected from list order.

## Acceptance

Use a signed-in browser to save Harbor Supply, select its exact version from Deploy, supply a database, review, return and confirm. Check the order reaches the subscriber, find the deployment in Operate and trace it to the saved version. Check version history, keyboard links, browser navigation, reload, narrow screens and the quick image and ACS routes. Preserve review invalidation, secrets, authorization and recovery. No new backend, cloud work or release.
