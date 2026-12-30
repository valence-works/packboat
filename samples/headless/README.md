# From an empty server to an application, without a browser

[`headless.sh`](headless.sh) installs Docker and Packboat on a new server, connects Azure, creates a registry and an environment there, builds an image with a package, deploys it, and checks what the application says. It uses only the `packboat` command and [the API](../../docs/public-api.md). Copy the parts that you need.

You need:

- A new server with Ubuntu 24.04 and a name, which people can open from the internet. [What the server needs](../../docs/one-server.md#what-you-need)
- [A login for Azure](../../docs/public-api.md#connect-azure) that works in one resource group.
- The package of [`src/HelloFeature`](../../src/HelloFeature): `dotnet pack src/HelloFeature --output .`

As root on the server:

```sh
export AZURE_TENANT=... AZURE_SUBSCRIPTION=... AZURE_CLIENT=... AZURE_GROUP=... AZURE_SECRET=...
export REGISTRY=acmeimages # The name in Azure, which nobody else may have
bash headless.sh packboat.example.com Acme.Hello.0.1.0.nupkg "Hello from the Nuplane developer portal."
```

This Packboat has no website. For one where people [sign in with your own provider](../../docs/sign-in.md), set `PACKBOAT_CLIENT_SECRET` and add the options that `packboat install` takes. The first lines of the script show them for Microsoft Entra.

When it stops halfway, run it again. It goes on where it stopped. It makes no backup, so [set one up](../../docs/one-server.md#backups) before you keep the server. Azure sends a bill for everything it creates, until you delete it there.

[What happened in a real run](../../docs/product/checkpoint.md#the-public-api--step-8-of-8)
