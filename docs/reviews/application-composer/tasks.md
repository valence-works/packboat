# Applications by task

The three task pages described here were replaced by [one list and three views per application](../deploy-and-operate/README.md). The checks below are the record of the earlier screens.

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

## Try it locally

[Design](tasks-design.png) · [Deploy](tasks-deploy.png) · [Deployment inputs](tasks-setup.png) · [Phone layout](tasks-setup-mobile.png) · [Operate](tasks-operate.png)

Start the [local catalog and requirements preview](metadata.md#try-it-locally). The preview supplies images and descriptors. In a fresh workspace, use the [Harbor Supply walkthrough](catalog.md#try-harbor-supply) to create the design first.

1. Open **Applications → Design**. Use **Open version** to inspect the diagram. **Set up deployment** carries the current deployment inputs across for an unchanged saved version. An edited design needs a new version.
2. In **Deploy**, choose **Deploy version** for Harbor Supply. Expand **Earlier versions** to select an older version. The setup page holds the design fixed and lists missing inputs. Select **Local Docker**, **New dedicated server**, a unique resource name and a local administrator password of at least 12 characters. Keep the password for the retained data volume.
3. Select **Review deployment**. Verify the destination, version, images and connections. **Back to inputs** keeps the entries for this review. A destination change clears assignments. **Deploy application** starts the work.
4. In **Operate**, open the deployment and select **order-desk**. Choose **Open app** and place an order. Open **dispatch-board** to check delivery. Follow **From version 1** back to the design. Shared resources keep their own lifecycle.
5. For a single image use **Deploy an image**. For a Rivetline export choose **Import requirements**. Reopen that application's receipt through its placement in **Operate**.

## Local verification

Product revision `a13c912` on `codex/packboat-consolidation`. The test workspaces are disposable and separate from the interactive preview. Use the [local prerequisites](metadata.md#try-it-locally) for the pilot, fixture images and PostgreSQL import. The Kubernetes script creates and removes a local kind cluster.

```sh
npm --prefix src/Web run build
npm --prefix src/Web run test:e2e -- Sqlite --application-definitions
npm --prefix src/Web run test:e2e -- Sqlite --application-composer
npm --prefix src/Web run test:e2e -- Sqlite --requirements-import
tests/local-kubernetes.sh Sqlite --catalog-composer
```

* Saved versions. The browser opened the older version through **Deploy v1**, returned through browser history, deployed v1 from the editor, and verified a peer read. Saving a later version left the deployed version intact. The saved definition excluded local volume names and secret values.
* Single image. The relay ran with its declared settings, explicit false value and protected input. Its token carried from the editor to deployment in memory, disappeared on reload and authenticated the runtime request. Extension, outage, recovery and removal also passed.
* Layout and navigation. Signed-in Chromium exercised the three task links, keyboard controls, direct URLs, Back, reload, narrow workspace menu, missing-input checks and cancel. The 360-pixel setup and review fit without horizontal page scrolling. A 320-pixel dark-mode check included expanded image details. Design and Deploy lists skipped live deployment polling. Operate refreshed observations.
* Harbor Supply. In a separate signed-in workspace the operator deployed the saved version through the new setup page, reopened the inputs after a rejected stale review and traced the running application back to its source. Order `67fa6311-3d73-47b6-8cab-9269affede21` survived reload on Docker and reached Dispatch Board over MQTT. The same saved design and digests ran on local Kubernetes through the existing editor. The cluster used its own database and broker. Removing and redeploying there retained the order. Removing Docker still allowed a new order and delivery on Kubernetes. The script removed its test cluster.
* ACS. Local Development and Staging placements accepted the reviewed shared PostgreSQL import. The second import went through **Deploy → Import requirements**. The browser followed **Check status** to the correct receipt. The pilot verified independent PostgreSQL data and read it back after restart in both environments. A viewer landed on Operate, saw no deployment action, and could not open the composer via its URL. The server refused unauthorized reviews and applies.

An earlier run caught an accessible-name mismatch on described secrets, now corrected. A separate receipt check timed out during navigation. The test now waits for the selected placement URL and then checks the visible status. This work covers Applications. Imported placements continue to use their existing receipts under Deployments, and the interactive preview uses local Docker only.
