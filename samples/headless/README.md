# From an empty server to an application, without a browser

[`headless.sh`](headless.sh) installs Docker and Packboat on a new server, connects Azure, creates a registry and an environment there, builds an image with a package, deploys it, and checks what the application says. It uses only the `packboat` command and [the API](../../docs/public-api.md). Copy the parts that you need.

You need:

- A new server with Ubuntu 24.04 and a name, which people can open from the internet. [What the server needs](../../docs/one-server.md#what-you-need)
- A login for Azure that works in one resource group. [This script](../../src/Cli/Files/azure-login.sh) makes one, in the [Azure Cloud Shell](https://shell.azure.com) with Bash. First choose the group at the top, and put your own name in place of `{address}`. It shows the tenant, subscription, client and group on one line, and then the secret.
- The package of [`src/HelloFeature`](../../src/HelloFeature): `dotnet pack src/HelloFeature -p:PackageVersion=0.2.0 --output .` Take a new version when you change it, because Packboat refuses other contents under a version that it already has.

Copy `headless.sh` and `Acme.Hello.0.2.0.nupkg` to the server. Then, as root in Bash:

```sh
export AZURE_TENANT=... AZURE_SUBSCRIPTION=... AZURE_CLIENT=... AZURE_GROUP=...
export REGISTRY=acmeimages # The name in Azure, which nobody else may have
read -rsp "Secret: " AZURE_SECRET && export AZURE_SECRET
```

```sh
bash headless.sh packboat.example.com Acme.Hello.0.2.0.nupkg "Hello from the Nuplane developer portal."
```

This Packboat has no website. For one where people [sign in with your own provider](../../docs/sign-in.md), set `PACKBOAT_CLIENT_SECRET` and add the options that `packboat install` takes. The first lines of the script show them for Microsoft Entra.

When it stops halfway, run it again, and it goes on where it stopped. If it was building or deploying, wait a few minutes first, because Packboat finishes that by itself. The key in `/root/packboat.key` works for one day. For another one, run `packboat key revoke proof`, delete the file and run the script again.

The script makes no backup, so [set one up](../../docs/one-server.md#backups) before you keep the server. Azure sends a bill for everything it creates, until you delete it there.

[What happened in a real run](../../docs/product/checkpoint.md#the-public-api--step-8-of-8)
