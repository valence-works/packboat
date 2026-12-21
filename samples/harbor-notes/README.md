# Harbor Notes with MongoDB

This small local example reads and writes notes using the MongoDB driver. Packboat can deploy both images together or manage them as individual services. The application uses the service name in `MONGO_HOST` on port 27017, with `MONGO_USER` and `MONGO_PASSWORD` for the `admin` authentication database.

## Deploy together in a prepared workspace

1. Open **Workbench → Applications → Group services or use an example → Deploy Harbor Notes**. Keep the new database option for a self-contained pair. To reuse a running MongoDB service, select it and use its current credentials.
2. Enter a disposable database password. Keep it with the volume. Reusing an initialized volume requires its original credentials.
3. Choose **Review application**. Check ownership, service names, resolved image digests, local endpoint and database storage. Choose **Deploy application** once. Packboat starts the new database before the web app.
4. Select the connection to see its address. Once a database read succeeds, choose **Open app**, save a note and reload. Select a service in the diagram to reach its individual controls.

If both services already run, choose **Group existing services**. Packboat reuses the exact connected launches and leaves both shared by default. **Ungroup** keeps every container. **Remove application** removes owned containers only and retains named volumes. If startup fails, inspect the partial deployment, then remove it or ungroup it before trying again.

Both copies of this example use `harbor_notes.notes`. Reusing one MongoDB instance lets them see the same notes. To isolate two applications, give each a database and its own scoped account, and use images that can select those databases. The [Score experiment](../score/README.md) exercises one such scoped account independently.

## Deploy individually

1. Open **Deployments → Advanced standalone deployment → Use MongoDB example**. Keep the service name `mongodb` and the volume. Choose **None** under Local endpoint if only containers need access. Enter a disposable password, review and confirm.
2. Once MongoDB is running, choose **Advanced standalone deployment → Use Harbor Notes example**. Check **Connect to** and enter the same database credentials. Review and confirm.
3. Choose **Open app**. Save a note and refresh. Stop and restart Harbor Notes. Open it again from Packboat, since Docker may assign a different loopback port. The note should still be there.
4. Stop MongoDB and refresh the app. It reports the outage. Restart MongoDB and refresh once the database is ready. Remove the app independently when finished. Removing the database container retains its volume and initialized password.

The sample uses the MongoDB example’s administrator account for local testing. Use only disposable data and trusted images. All named containers in the same workspace can communicate. **Connect to** supplies the selected host name and checks the reviewed service is still running at launch. It does not configure firewall rules, share passwords or manage startup order. The app has no user authentication and listens through a loopback port.

## Prepare a local development registry

Use the local Docker runner and enable `Oci__LocalExample=harbor-notes` on the Portal. In the registry source selector, copy the exact local registry and namespace for the organization. From the repository root, replace the placeholders below with that loopback registry and namespace.

```sh
image="127.0.0.1:<port>/packboat/external/<organization-id-without-hyphens>/harbor-notes:1.0"
docker build --provenance=false -t "$image" samples/harbor-notes
docker push "$image"
```

The example fills an ordinary registry form. Without the shortcut, select this image, use the service name `notes`, choose MongoDB and set the host variable to `MONGO_HOST`. Publish HTTP on container port 8080 with application path `/`. Add the two credential variables and mark the password secret.

Docker normally allocates a bridge automatically. If its default pools are exhausted, the operator can pre-create a labeled bridge on a free private subnet. Set `org` to the hyphenated lowercase organization UUID and `subnet` to an available CIDR for that workspace.

```sh
docker network create --driver bridge --label "io.packboat.services=$org" \
  --subnet "$subnet" "packboat-services-$(printf '%s' "$org" | tr -d '-')"
```

The opt-in browser test builds the sample in a disposable local registry. It needs Docker Hub access and an available Docker address pool. Set `PACKBOAT_PILOT_SUBNET_SERVICES` to a free subnet to pre-create the test bridge.

```sh
npm --prefix src/Web run test:e2e -- Sqlite --docker-hub
```
