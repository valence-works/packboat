# Sharing a local resource across applications

A workspace operator wants two independently deployable applications to use one database server without sharing data or administrator credentials. The workspace owns the shared instance. A dedicated instance belongs to the application that creates it. A binding belongs to a consumer and names the service, database and environment keys. Provider details live in trusted adapters. Raw image connections remain available.

## Sketch and acceptance

- **Resources** shows the provider, status, ownership and links to consumers. Create a workspace resource through a review of its private endpoint, pinned image and named storage. Use the existing deployment inspector for individual controls. Show interruption impact and block removal while in use.
- **Compose application** keeps the canvas and inspector. Select a new consumer and choose **Add resource**. Pick a running workspace resource or create a dedicated one. Pick a logical database and review the exact scoped account and settings before deploying. Only the server receives its bootstrap credential.
- **Application → connection** shows the binding. Change the database or restore its previous selection. Review the consumer that will restart, the applications that stay on their current settings, image digest and data implications before confirmation. Back preserves inputs. A failed readiness check restores the preceding container. A stale review cannot change the deployment.
- Keep the operator in context on errors. Empty and read-only views explain the available actions. Use the existing panels, keyboard controls, responsive service list and text equivalents. No new visual language or orchestration platform.

Prove the two applications can write different notes to isolated databases, observe and recover from a provider outage, rebind and restore one without rebuilding or interrupting the other, and remove independently. Test dedicated creation, authorization, stale reviews, retained data and removal guards. Existing containers, hosted releases and Elsa GA remain independent.
