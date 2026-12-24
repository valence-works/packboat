# Service Gallery · local pilot

A deployment manager starts with an empty workspace or a design in progress. They want to run a single service or connect an ASP.NET Core API and a worker without copying addresses or secrets into a diagram.

    Design → Service gallery → inspect a service, version and launch profile
        Deploy a service → deployment inputs → review → confirm
        Add to design → connect compatible services → save version → set up deployment
    Operate → open Orders → place an order → see the worker process it

Use the same gallery inside the existing canvas. Keep technical image details and catalog authoring available in context. Keep an existing draft on cancel, inspection failure or incompatible choices. Show empty and loading states. Restrict changes to deployment managers and keep registry and operator permissions intact. Show only reviewed secret recipients. Saved versions retain exact image pins, ordinary profile settings, input names and logical edges. Credentials and server selection belong to the environment.

Prove the outcome in a signed-in browser, including keyboard navigation, narrow layouts and a rejected broker mismatch. Verify a PostgreSQL write and read, a RabbitMQ delivery, a Redis cache hit and recovery after restart. Deploy the same saved version to a disposable local namespace with a separate database grant. Keep staging and publication on hold.

## Try it locally

Use the repository's [local test prerequisites](../../../README.md#exercise-the-first-slice), including Docker, the .NET SDK, the web dependencies and Playwright Chromium. From the repository root, build the web client and solution. The following preview uses disposable local identities, SQLite and a loopback registry. It needs access to the base images, PostgreSQL and NuGet packages.

```sh
npm --prefix src/Web run build
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run test:e2e -- Sqlite --service-gallery --keep-preview
```

Open the printed **Packboat preview** link in a private browser window. Use the local development account `pilot-owner@example.invalid` with password `nuplane-local-only`.

1. In **Applications → Design → Service gallery**, select **Orders API** and leave **Orders with worker and infrastructure** selected. Choose **Add to design**. The second profile adds just the API so you can choose providers yourself.
2. Name the application **Orders**. Inspect the database, event and cache connections. Select **Save version**, then **Set up deployment**.
3. For **Local Docker**, select **New dedicated server**, enter a unique name such as `orders-store` and supply a new disposable administrator password of at least 12 characters. Keep that password for the data volume. Choose **Generate connection passwords** for the listed recipients.
4. Choose **Review deployment**. Verify the destination and connections, then **Deploy application**. In **Operate**, open **orders-api** and choose **Open app**. Place an order. The worker consumes the RabbitMQ message and updates Redis. The order list comes from PostgreSQL.
5. For a separate service, pick **Redis**, **RabbitMQ** or **PostgreSQL** from an empty design and choose **Deploy service**. PostgreSQL opens workspace resources. Redis offers two memory limits. Use **Add to design** to compose instead.

Remove any manually deployed services through Packboat before stopping the preview. Named database volumes retain data. Treat preview credentials as disposable. Never expose this development environment to the internet.

## How it works

The same gallery shows authorized operator and workspace image descriptions. The [Orders sample](../../../samples/orders/gallery.json) supplies five entries. The [local installer](../../../samples/orders/install.mjs) builds the four application images, reads the resolved digests from the private loopback registry, and installs the descriptions in that workspace. PostgreSQL uses a separately approved image and provider. Registry access still controls discovery. The preview does not contact a public marketplace.

An operator can add a version, summary, named profiles, ordinary setting values and sibling service IDs to a descriptor. A starter expands once into standard graph members. A unique compatible offer is required for every automatic edge. Reviewed credentials are generated only for matching operator-declared password groups with blank inputs. Existing secrets and grants stay untouched. An application version stores the resolved graph. It does not rerun a starter on reopen.

The broker and cache are for development. Redis intentionally discards its cache on restart. The sample reports a failed publisher confirmation separately from a successful database insert. It has no transactional outbox, broker replication, order authentication or backup service. The Kubernetes operator fixture supplies its own disposable PostgreSQL service and grant. Only the local Docker provider creates a dedicated database server.

## Local evidence

[Service gallery](gallery.png) · [Narrow screen](gallery-narrow.png) · [Connected application](gallery-design.png) · [Order processed on Kubernetes](gallery-kubernetes-order.png) · [Two-target receipt](gallery-result.json)

The local changes are recorded in `35e401e` on top of `84699c2`. The [signed-in browser test](../../../tests/service-gallery.mjs) uses SQLite for the Packboat portal. PostgreSQL stores the application's orders.

* Run `sqlite-nE71lG` used `tests/local-kubernetes.sh Sqlite --service-gallery` with kind and kubectl. One saved version ran on Docker and in a new local namespace. All four workload digests matched. Each database had its own data. An order reached the worker through RabbitMQ and came back from Redis on both targets. After restarting PostgreSQL and Redis on Docker, and Redis on Kubernetes, the first reads used PostgreSQL and a second order reached each worker. The test removed the disposable cluster.
* The UI checks cover keyboard navigation, narrow layouts, profile defaults, resource preselection, cancel, save and reopen, separate generated credentials and redacted reviews and logs. A deliberately incompatible Redis assignment for AMQP was rejected. Standalone checks reach the setup screens. The actual service launches were exercised together through Orders.
* Earlier attempts caught a missing provider selection on navigation and a restrictive file mode in the cluster harness. The image now makes the published application readable by its non-root runtime user. The final diagram spacing and heading adjustments followed the two-target run. The signed-in preview verified five separate clickable port labels. Run `sqlite-Dbrzgo` repeated the Docker journey after those changes and checked the port buttons for overlap.
* The web build, .NET build and OCI metadata checks passed. The solution reported existing NU1903 package warnings for YamlDotNet and Microsoft.Bcl.Cryptography and a separate Aspire CLI warning. Review dependencies before a public rollout. These checks cover local registry images preloaded in a disposable cluster, without public DNS, TLS, a remote operator installation or a production database.
