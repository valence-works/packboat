# Applications on local Docker

An application groups two named services connected on the workspace network. Open **Workbench → Applications → Create application**. The first joint deployment is [Harbor Notes with MongoDB](../../../samples/harbor-notes/README.md). An existing pair can use other images if both services are running and Packboat knows their dependency.

## What changes

- **Group existing services** saves the selected launch IDs without issuing Docker lifecycle commands. Both services start as shared. Only one application can own a given launch.
- **Deploy Harbor Notes** reviews both pinned images and any named volume, then starts the database before the web service. A new database has no published host port. A running database stays shared. Packboat does not read its password from the container.
- Select a service to inspect its image, storage and endpoint, or select the arrow to inspect the connection. For Harbor Notes, **Ready** requires a successful read through the web app with the expected database host. A failed read can leave both services running. Other pairs show the declared dependency and process status only.
- **Ungroup** keeps every container. **Remove application** stops and removes owned launches in reverse order. References from another application or a dependent service block removal. Named volumes stay in place. Inspect a partial failure before removing or ungrouping it.

## Scope and evidence

The [portal](../../../src/Portal/ContainerApplicationEndpoints.cs) uses the existing registry review, workspace permissions and a protected 15-minute confirmation. The [runner](../../../src/Runner/ServiceApplications.cs) records application membership next to the service journals. A replacement with the same service name cannot silently take the place of the selected launch. The runner serializes application operations per workspace. This local pilot does not provide transactional rollback, an arbitrary graph editor or hosted deployment.

Run the [signed-in browser test](../../../tests/container-applications.mjs) with the Docker Hub test below. It uses a disposable organization, local registry, Docker bridge and named volumes. If the machine has exhausted its Docker address pools, set `PACKBOAT_PILOT_SUBNET_SERVICES` to an available private subnet.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
```

## Local results on 21 December 2026

- [Desktop](application-1366.png) and [375px](application-375.png) show the two newly created containers. The signed-in browser saved a note through Harbor Notes and found it after reload.
- The existing pair retained both container IDs across grouping and ungrouping. A stopped database invalidated a pending review. After restart the application could read again. Another organization could not read the group.
- A second application reused the first database. Removal of its owner was blocked until that dependency was gone. Removing the consumer kept the database running.
- [Failed read](application-degraded.png) shows what happened with an incorrect password. Both containers remained running and the application was degraded.
- In the existing local preview, the original container IDs and uptime were unchanged. The application reopened by URL and read notes again after a Portal and Runner restart. In the dark theme, keyboard navigation opened MongoDB's deployment and returned to the diagram. Back preserved an edited ownership choice and Cancel discarded the draft.
- Removing the final owning application removed its web service and MongoDB container, retained the named data volume and left the pre-existing pair running. The test cleaned up its own containers, network and volumes afterward.

The solution build, web build, OCI registry checks and the complete SQLite Docker Hub browser test passed on Linux ARM64 containers. The build retained the existing Microsoft.Bcl.Cryptography 10.0.2 advisory and Aspire CLI bundle warnings.
