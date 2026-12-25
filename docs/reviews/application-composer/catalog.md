# A catalog for composing applications

A workspace owner starts with an image reference. They inspect it, name its inputs and offered endpoints, check the exact image and save a description for teammates. A deployment manager starts with the catalog, adds services, connects the matching sockets, reviews the settings and deploys a saved version. An order placed in the browser must appear in MongoDB and reach a shipping subscriber through MQTT.

## Interaction sketch

- The list beside the application canvas shows described images and an **Image catalog** action. Select or drag an image onto the diagram. A single image can still use the quick editor.
- The catalog opens over the draft. It shows who supplied each description, its digest and interfaces. Owners can inspect an authorized repository or open a local descriptor for review, edit repeated requirements and offers and explicitly save. Cancel leaves the draft unchanged. Deployment managers may use and export descriptions. Operator entries stay read-only.
- Each service shows its inputs and outputs. Select a requirement to see matching outputs and rejection reasons. Drag to an output or activate the two controls with a keyboard. Leave technical links in the inspector. Use a stacked layout at narrow widths.
- Unknown images retain manual wiring. Inspection failures, overlaps, stale changes and incompatible drops must preserve authored values. During inspection or save, disable duplicate actions. A saved version keeps the existing pins, relationships and logical database requirements. Assignments and secret values stay separate.
- Keep the existing auto layout so new services and restored versions behave alike. Avoid a separate diagram mode. Test the actual browser at desktop and phone widths, save and reopen the graph, and verify one action across the deployed containers.

## Try Harbor Supply

Run from the Packboat checkout with the usual .NET, web, Chromium and Docker test prerequisites. Pick a free Docker subnet. The isolated test workspace starts with two editable descriptions plus the operator's original six entries. Nothing is deployed from the canvas until you approve it.

```sh
dotnet build Nuplane.Portal.slnx --no-restore
npm --prefix src/Web run build
PACKBOAT_PILOT_SUBNET_SERVICES=10.239.84.0/28 npm --prefix src/Web run test:e2e -- Sqlite --catalog-composer --keep-preview
```

Open the printed loopback address in a private window. Use the local `pilot-owner` account from the [development login guide](../../../README.md). If needed, choose **Applications → Compose application**.

1. Name the application **Harbor Supply**. Click or drag **Order Desk**, **Dispatch Board**, **MongoDB** and **Mosquitto** onto the diagram.
2. Connect **Order database** to **MongoDB · 27017**. Connect **Order events** on both services to the same **MQTT 5 · 1883** offer. Drag from an input to an offer or select each in sequence. Keyboard users can activate each with Enter. **Choose provider** also works without dragging.
3. Choose **Save version**. Select **documents · server**, choose **New dedicated server**, enter a unique server name such as `supply-data` and use a new disposable password of at least 12 characters. Review the four containers and select **Deploy application**.
4. Once ready, select **order-desk** in the deployment and choose **Open app**. Repeat for **dispatch-board**. Place an order. Reload Order Desk and compare its order number with the one that appears automatically on Dispatch Board. The board receives MQTT messages and has no database connection.
5. Remove the test application before stopping the preview with Ctrl+C. Use test data only. This local broker permits anonymous access on the workspace network.

## Describe your own image

Open **Image catalog** while composing. Expand **Image and interfaces** to inspect a description. A workspace owner can choose **Describe image**, select an authorized registry and inspect a tag or digest. Inspection supplies the platform, exposed TCP ports and declared variable names. Authors supply the meaning of those inputs and the interfaces the software actually implements.

Use **Add requirement** for each consumer input. Map a network dependency to its host and port variable names, or a managed database to its variable prefix. A shared connection name requires consumers in this application to select the same provider and port. Add one offer per internal port, then save. Matching checks protocol, role, requested features, the kind of connection and the actual wiring. The runner continues to manage credentials. A description never translates protocols or installs a client in a container.

**Export descriptor** writes an ordinary image description to local JSON. In **Import descriptor**, review its interfaces and inspect the same digest in an authorized repository. An identical copy at a different registry can be selected. Replacing an existing description requires explicit confirmation. Operator entries stay read-only. Managed database approvals remain operator-owned. The [example metadata](../../../samples/guided-composer/order-descriptors.json) is fixture input. The [local harness](../../../tests/guided-composer.mjs) fills in the registry, repository and digest after building each image.

## Pilot boundaries

- One local portal process owns the directory configured by `Composer__Directory`. The original operator file is `<workspace-id-without-hyphens>.json`. Atomic owner saves go to a separate `<workspace-id-without-hyphens>.descriptors.json` in the same directory. With the directory unset the manual flow remains available. Registry grants still determine visibility.
- This local format supports 64 workspace descriptions and up to 12 requirements and 12 offers per image, with 24 distinct input variables and at most one managed database per consumer. Saved versions retain pinned images and logical wiring. Catalog changes invalidate outstanding Docker reviews. They do not update a running application.
- Dispatch Board holds its latest 30 events in memory. The broker retains the last published message. The sample demonstrates delivery for the same order. It has no transactional outbox or guaranteed replay of order history.
- This walkthrough covers Docker. [Harbor Supply on two targets](harbor-supply.md) uses the same catalog and saved version on local Kubernetes. Cloud provisioning, remote publishing, Dapr and a public interchange standard remain outside the pilot.

## Local evidence

Tested code revision `ced024e7081bbfcd4a2ee470510b0c36e5054553` on the local multi-target branch, based on `ab3e800`. The .NET build succeeded with the existing Aspire CLI bundle warning. The TypeScript and web production build passed. Run the same command as above with each of the following flags in place of `--catalog-composer --keep-preview`. Use a separate subnet for each concurrent run.

| SQLite and Chromium run | Observed on local Docker |
| --- | --- |
| `--catalog-composer` · `sqlite-8vvCD0` | Inspected an image, authored two requirements and two offers, exported and reimported the description, imported Dispatch Board and reopened the catalog. Unknown fields, duplicate inputs and ports, mismatched registry, stale saves and replacement of operator metadata were refused. |
| Same run | An incompatible drop left no wire. Dragging and keyboard activation made three connections. The browser saved and reopened version 1 with five variable mappings. Editing the catalog invalidated the first deployment ticket with HTTP 409 and no deployment. A fresh review started all four containers with the reviewed digests. |
| Same run | The Order Desk UI submitted a Brass compass. Reload and a second read returned order `250e94fc-bb2a-4242-b24d-7ec34878ca03`. Dispatch Board independently received the same ID, item and timestamp through Mosquitto. |
| `--application-composer` · `sqlite-92wtV0` | The single-image path, hidden secret, extension to three running services, both peer reads, outage, recovery and removal passed. |
| `--guided-composer` · `sqlite-XwrjTa` | Harbor Notes saved and read a note with private MongoDB. Both Mosquitto and EMQX passed live and retained QoS 1 delivery. Missing, wrong, misconfigured and split providers were rejected. |

A separate fresh login in the isolated preview saw eight entries. The provider chooser added MongoDB and Mosquitto, reused the broker for the other consumer and preserved the three connections after cancelling a descriptor edit. Tested the editor at 390 pixels wide. This preview started without a deployed application.

The first browser pass needed accessible role selectors for the two lists. A retry exposed a layout shift after an incompatible drop. The warning now stays in the inspector. The first four-container run also showed why HTTP startup alone is insufficient. The subscriber lacked its C JSON library. Its image now includes the library and both client images check their executables at build time. The complete order check passed on rebuilt images. No full cross-target suite, external deployment or registry publication was performed.

[Catalog](catalog-list.png) · [Editor](catalog-author.png) · [Connected application](catalog-wired.png) · [Narrow screen](catalog-narrow.png) · [Order Desk](catalog-order.png) · [Dispatch Board](catalog-dispatch.png)
