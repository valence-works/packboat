# Find and inspect an environment

An organization member opens **Environments** from the workspace rail, searches by the recorded name, and filters by whether visible service placements exist. Cards make the first visit easy to scan. The table uses the same rows and supports comparison. The operator can inspect an environment from either layout, follow an authorized placement in the shared inspector, and continue to Business Map with the selection intact. [Approved design study](https://packboat-environment-design-study.sfmskywalker.chatgpt.site/) · [Operations handoff](https://github.com/valence-works/packboat/issues/64#issuecomment-7379337540)

Keep the existing Packboat shell and entity artwork. Use Environment, Service placements and Logical services from the current domain. Counts follow the graph's authorized placement relationships. The environment directory has no live runtime observation. Show that as unavailable, except for applications that Packboat runs in Azure, where the last rollout gives the status. Keep configuration timestamps labeled as configuration. An owner can open the existing configuration page. The directory uses the existing organization-scoped read.

Keep the selected environment in view when filters hide its row. Use normal links and buttons for selection, layout and actions. Below the desktop layout, place the inspector in the same column as the directory. Address the layout, search, filter and selection so a reload or browser history restores them. Test empty, filtered, unavailable, unauthorized and failed reads. An operator can reset filters or retry the read.

A separate read-only resource map and runtime severity are later increments of [#64](https://github.com/valence-works/packboat/issues/64). Inventory, release and activity expansion and the [C4 explorer](https://github.com/valence-works/packboat/issues/67) retain their own acceptance. [Shared inspector review](../operations-inspector/README.md)


## Signed-in implementation evidence

The browser signed in as a developer in Pilot Engineering. The existing system API returned Production and Staging with an authorized service placement each, plus an empty sandbox. The same records drove both layouts. The developer followed an exact placement into Business Map and back. The owner used the existing configuration form to create an environment and saw it in the directory.

| View | What to look for |
| --- | --- |
| [Desktop cards](cards.jpg) | Environment avatars, placement counts and a direct link to each environment's map |
| [Desktop table and inspector](table-inspector.jpg) | Staging selected with keyboard focus on the inspector and an inspectable placement |
| [Tablet table at 768px](tablet-table.jpg) | Production matches the filter while the inspector retains Staging. This independent run includes the environment added by the owner. |
| [Compact dark table at 320px](compact-table.jpg) | Runtime observation stays visible with the environment name and the inspector flows under the table |

The [signed-in test](../../../tests/environment-overview.mjs) exercises keyboard activation, search and placement filtering, focus during refresh and retry, filter resets, direct map links, scoped selection, Back and Forward, an unchanged active rail link, reload, missing and unauthorized resources, retry after HTTP 503, and the existing owner path. It checks reflow at both narrow widths, 24px link targets at 320px, and sampled text contrast in both themes. The member session issued zero API write requests.

From a built checkout, run `node tests/slice.mjs Sqlite --environment-overview` or substitute `SqlServer`. The scenario also runs inside the existing First slice CI matrix.
