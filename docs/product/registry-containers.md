# Deploy an existing container locally

An owner has a public image and wants to run it without a build project. On the local Docker target, offer public Docker Hub alongside authorized sources. Keep registry publishing credentials separate. Follow [decision 0008](decisions/0008-image-build-providers.md) and the existing [external deployment](https://github.com/valence-works/packboat/pull/37) confirmation and lifecycle for each container.

1. **Find**. Container registries opens the single-image application flow. Deployments retains the advanced standalone path. Start with a blank image or fill an editable MongoDB example. No pull or launch on selection.
2. **Configure**. Show source, repository, tag and name above local networking, then optional storage, variables, container user and restart policy. Keep one loopback port and one named volume. No host paths. Make secret values write-only in the review and history.
3. **Review**. Show the resolved digest, target, settings and whether storage is new or retained. Allow edits without losing the draft, explain errors, and require a fresh review after changes. Leaving cancels. Readers see the receipt, owners confirm. Never silently replace an occupied target.
4. **Use**. Show a browser link for HTTP or a copyable local address for TCP. Retain the named volume on removal. Prove an authenticated write survives a second reviewed deployment and that removing the container frees the slot.

Preserve capability restrictions and organization isolation. The MongoDB example supplies image-specific defaults as form data. Neither the registry resolver nor the runner knows database semantics. This is a local pilot, independent of hosted delivery and Elsa GA.

## Several containers in one workspace

An authorized builder wants a small web application backed by MongoDB. From Deployments, review the MongoDB example, give it a service name, set a password, and confirm. Its receipt remains visible when another container starts. Choose the Notes example, select the running database and re-enter its credentials. Review the image, service address, storage and exposed port. Confirm and open the application to write a note.

Use a short list above the selected receipt. Show each service name, status and internal address. Selection, logs, history and lifecycle actions belong to that service. Distinct names on a workspace Docker network let the app use a stable DNS name. Clearing the service name keeps the original standalone deployment path. Preserve older templates, existing histories and project deployments. No dependency starts, stops or removals occur implicitly.

Keep drafts on errors, support backing out before confirmation, reject duplicate names and volume sharing, and recheck the selected dependency at confirmation. Protect secrets as in the original pilot. Read-only members may inspect services. Exercise a real write, reload, independent restarts, retained data and selective removal, including narrow layouts. This extends the owner-approved local container pilot independently of release deployment and Elsa GA.

## Applications · local Docker

An operator wants to see Harbor Notes and its database together, then repeat the deployment without hand-wiring containers. The owner selected both managed and shared services. In Workbench → Applications, choose an existing connected pair or start a Harbor Notes deployment. The existing path keeps both services shared by default and offers explicit ownership per member. A fresh deployment owns its web service and either creates a private MongoDB service with a named volume or references a running database. A single password entry is protected with the review. Show the resolved images, exact service names, connection, storage, ports and ownership before confirmation. Back preserves the draft. Cancel discards it.

A compact connection diagram is also the inspector selector. Keep direct access to each deployment. Show container status separately from a successful application read. A failed database connection should be visible even when both containers run. Never infer ownership from a name or silently adopt a replacement. Members can inspect. Only builders can confirm or remove. Keep partial failures inspectable. Ungroup preserves all services. Explicit removal stops only owned launches in reverse dependency order, protects shared use and keeps named data.

Verify group creation against the running pair without changing either launch, reload, keyboard navigation, narrow layouts, stale confirmation, a new two-image deployment, real note persistence, database outage and recovery, shared references and selective removal. This is separate from project release deployment, hosted targets and Elsa GA.

## Applications as the starting point · local Docker goal

An operator has a registry image and wants to run it here. Open Applications, choose Deploy an image, enter the image, inspect the available settings and choose a private service or a loopback endpoint. Review the pinned image and storage, then deploy. The saved application has one service. The operator can add services later without restarting the first.

For several images choose Compose application. The canvas stays beside the selected service on desktop and above it on mobile. Select a consumer, pick a provider and supply the environment variable that receives its address. Show direction, names and the resulting value. Secret values remain write-only. Allow several consumers or dependencies and reuse of running services. Review lists existing and new members in startup order, storage, port exposure and configuration names. Back preserves edits. Cancel discards them. Reject cycles, stale launches and duplicate ownership before making changes.

Show loading, empty and read-only states. Distinguish running containers, verified HTTP readiness and failed dependencies. Link each service to its controls. An interrupted deployment retains the partial receipt for inspection and cleanup. Ungroup preserves services. Removal needs confirmation and retains named volumes. Test a single deployment, extending it, a connected graph, signed-in review, mobile and keyboard operation, an outage and recovery. No hosted target changes.
