# Connecting described images

An application author with deploy access starts in the existing application canvas with a locally approved image. They want to see what the image needs and connect it without looking up environment variable names.

1. Choose a described image or inspect an exact match manually. Show the unresolved requirement on the canvas.
2. Select the requirement. Offer compatible services already on the canvas first, then approved additions. Explain incompatible choices. Keep grants and secrets in the existing environment controls.
3. Show the connection on the graph. Save and reopen the same definition, review the actual changes and explicitly deploy. Dismissing a choice leaves the graph untouched.

Use the current graph and inspector to avoid a second wizard or a new runtime. Unknown images retain manual wiring. Preserve quick single image deployment. Show failed inspection, unresolved needs and conflicting inputs before review. Disable mutations during work and respect read-only access. Verify keyboard activation, narrow layout, both provider paths, and actual local Docker behavior.

## Try it locally

Use the repository's normal .NET 10, web, Chromium and Docker test prerequisites. Run from the repository root with a free local subnet. The optional subnet is useful on a Docker engine with many networks.

```sh
dotnet build Nuplane.Portal.slnx --no-restore
npm --prefix src/Web run build
PACKBOAT_PILOT_SUBNET_SERVICES=10.239.77.0/28 npm --prefix src/Web run test:e2e -- Sqlite --guided-composer --keep-preview
```

Open the printed loopback link. Sign in with the development owner from the [local account guide](../../../README.md). Select **Applications → Compose application** if needed. This is a disposable workspace. Use test data and a new throwaway database password. Remove any applications you create before stopping the preview with Ctrl+C.

- **Harbor Notes** opens the database requirement. Select **Add MongoDB**. Choose **New dedicated server**, give it a unique network name and a disposable administrator password of at least 12 characters. Review and deploy. Open the app and add a note. The app receives its own scoped credentials. You can also save a version and choose a database server after reopening it.
- **Orders publisher** and **Shipping subscriber** both use the same MQTT topic. Add both and pick **Add Mosquitto** or **Add EMQX** for either one. Use the existing broker for the other. The diagram shows two connections. Each carries a host and a port. Review and deploy. The samples send and subscribe to `order-17` on `orders/placed/v1`. There is no browser endpoint for these clients.

The brokers allow anonymous connections on the private workspace network. Other services on that network can reach them. Only use these sample images in a disposable local workspace. The runner retains its existing restrictions. The sample Mosquitto process runs as the image's unprivileged user.

## What Packboat learns

The operator supplies one optional private catalog per workspace at `Composer__Directory/<organization id without hyphens>.json`. The [pilot descriptions](../../../samples/guided-composer/descriptions.json) are local inputs. The [fixture](../../../tests/guided-composer.mjs) builds ordinary sample images, places them in the loopback registry and fills in their immutable registry, repository and digest before use. The independently described database must also match the existing approved database provider. A description grants no registry access and cannot supply commands or credentials.

The portal compares protocol, provider role, required features and connection inputs. Packboat recognizes manually inspected or reopened images using the same immutable identities. Unknown images keep the manual path. The browser proposes the matching connections and preserves conflicting authored settings. On local Docker, the portal rechecks actual launches and connections before issuing the existing review ticket. Changing the catalog invalidates outstanding local application reviews for that workspace. Saved versions retain ordinary service links and logical resources. They contain no descriptor-controlled secrets, server assignments or new execution instructions.

The original pilot handled one requirement or one offer per image. The [workspace catalog](catalog.md) now supports multiple requirements and offers together. A matching protocol alone cannot prove application behavior. The MQTT clients already speak the broker protocol and Harbor Notes already uses a MongoDB driver. The pilot has no Dapr dependency, runtime protocol translator, remote catalog or new public interchange format. Guided matching is limited to composing and reopening applications on local Docker. Existing deployment extension and Kubernetes paths keep their manual controls.

## Local evidence

[Database requirement](guided-notes.png) · [Choosing a broker on a narrow screen](guided-narrow.png) · [One broker and two clients](guided-broker.png)

On 22 December 2026 the following focused checks ran on Linux arm64 containers with local Docker 29.8.2 and a SQLite portal. Omit `--keep-preview` to run the assertions. Run `--application-composer` separately to exercise the existing quick path. Use independent subnets for concurrent runs.

| Check | Observation |
| --- | --- |
| Manual inspection | The identical tag with a different description digest received no suggestion. Restoring the matching description enabled keyboard navigation into provider selection. A conflicting authored input survived the attempted connection. |
| Harbor Notes | The saved and reopened version required a logical database. After a private server was assigned and deployed, a new note was read back from MongoDB. The password was absent from save, review and deploy responses. |
| MQTT | The saved Mosquitto version and direct EMQX review each connected the same two client images to one private broker. The shipping client received the live message. A new subscription in the client received the retained payload. The observed outputs were `1:0:orders/placed/v1:order-17` and `1:1:orders/placed/v1:order-17` for QoS, retain flag, topic and payload. |
| Review | Missing provider, consumer used as a broker, incorrect port, split providers for the shared topic and missing retained support were rejected. Changing an offer after review invalidated the deployment ticket. |
| Existing composer | One image grew into three services. Secret hiding, both peer reads, outage, recovery and removal passed. |

The initial negative test left the provider's own dependency disconnected, so review reported that missing dependency first. The revised test connects it before checking its role. The first broker deployment failed because the default startup attempted a privileged operation. Running the Mosquitto sample as its own user resolved it. No runner permissions changed. No cloud, Kubernetes, SQL Server or full-suite qualification was performed for this pilot.
