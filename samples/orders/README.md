# Orders

An ASP.NET Core API and a worker, with PostgreSQL, RabbitMQ and Redis. The API stores an order and sends a message. The worker reads it and fills the cache. [orders.yaml](orders.yaml) describes all of it as a [template](../../docs/application-file.md#a-file-as-a-template), with passwords that Packboat makes.

## Try it locally

You need the [local test prerequisites](../../README.md#exercise-the-first-slice), including Docker. From the root of the repository:

```sh
npm --prefix src/Web run build
dotnet build Nuplane.Portal.slnx
npm --prefix src/Web run test:e2e -- Sqlite --orders-template --keep-preview
```

This builds the four images into a registry on your computer and saves the template. Open the printed link in a private browser window, and sign in as `pilot-owner@example.invalid` with the password `nuplane-local-only`.

1. Choose **Create application**, and then **Deploy…**.
2. Under **Database server**, choose **New dedicated server**. Give it a name such as `orders-store` and an administrator password of at least 12 characters.
3. Choose **Review deployment**, and then **Deploy application**.
4. Select **Open app** and place an order. A moment later the page says that the worker processed it.

Remove the application in Packboat before you stop the preview. The volume of the database stays.

## What it isn't

The broker and the cache are for development, and Redis forgets everything after a restart. When RabbitMQ doesn't confirm a message, the API says so, but the order stays in the database: there is no outbox. Orders have no sign-in and no backup.
