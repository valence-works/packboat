# Packboat

Packboat helps teams compose, build, deploy and operate software across environments. Bring a compatible OCI image from an authorized registry, or build one from reviewed NuGet packages and CShells settings. Packboat verifies the image, publishes it, deploys it by digest and shows what is running.

![Packboat's Environments page, with Applications, Build, Environments and Settings in the menu on the left](docs/reviews/vertical-menu/environments.png)

## Install it on a server

[Install Packboat on one server](docs/one-server.md) with one command.

## Run locally

Install .NET 10, Node.js 22, Docker, Docker Buildx with an OCI exporter, and Skopeo. Use a Docker engine with the containerd image store or a Docker Container builder.

```sh
npm --prefix src/Web ci
dotnet pack src/HelloFeature -o .artifacts/packages
dotnet run --project src/AppHost
```

Open `http://localhost:5315` and sign in as `acme-dev` with password `nuplane-local-only`. This is a local development account. `contoso-dev` signs in to a second organization with the same password.

## Build and run your first image

1. Open **Build → hello-host → Build and publish**.
2. Choose `.artifacts/packages/Acme.Hello.0.1.0.nupkg` and review the build plan.
3. Choose **Build image**, then **Publish candidate**.
4. Copy the Docker run command from the published candidate, run it, and open `http://127.0.0.1:8080/demo/hello`.

To deploy an image you already have, open **Applications → Deploy an image**. The [user guide](docs/guide.md) covers every other task. Programs use the [API](docs/public-api.md). People [sign in](docs/sign-in.md) with your own provider.

## How it fits together

| Project | Responsibility |
| --- | --- |
| [AppHost](src/AppHost) | Starts everything locally with Aspire, including Keycloak and a registry |
| [Web](src/Web) | React and Tailwind user interface |
| [Portal](src/Portal) | ASP.NET Core API, sign-in and permissions |
| [Worker](src/Worker) | Background operations through Wolverine, and the Azure integration |
| [Runner](src/Runner) | Builds images and runs containers on local Docker or Kubernetes |
| [Persistence](src/Persistence) | EF Core model and migrations, plus contracts shared by the other projects |
| [Cli](src/Cli) | The `packboat` command that installs and maintains Packboat on one server |
| [CloudAccess](src/CloudAccess) | Tries a login for Azure, for the command and the API |
| [Client](src/Client) | The .NET client for the API, which also holds the types that the portal uses for it |
| [HelloFeature](src/HelloFeature) | Sample package for the walkthrough above |

Local data and build artifacts live under `.artifacts/dev`. EF Core uses SQLite by default and also supports SQL Server. The local runner shares your Docker daemon, so build only inputs you trust.

The code still uses the product's earlier name, Nuplane, in namespaces and assembly names.

## Exercise the first slice

```sh
dotnet build Nuplane.Portal.slnx
dotnet test --project tests/Packboat.Tests --no-build
npm --prefix src/Web ci
npm --prefix src/Web run build
(cd src/Web && npx playwright install chromium)
npm --prefix src/Web run test:e2e -- Sqlite
npm --prefix src/Web run test:e2e -- SqlServer
```

The end-to-end check also needs Python 3 and `unzip`. See [testing](docs/testing.md) for what it covers, the opt-in journeys and the staging check.

For schema changes, restore the local EF tool and add a migration for each context.

```sh
dotnet tool restore
dotnet ef migrations add <Name> --project src/Persistence --startup-project src/Portal --context SqlitePortalDb --output-dir Migrations/Sqlite
dotnet ef migrations add <Name> --project src/Persistence --startup-project src/Portal --context SqlServerPortalDb --output-dir Migrations/SqlServer
```

## Documentation

- [Documentation index](docs/README.md)
- [Product vision, roadmap and decisions](docs/product/README.md)
- [Azure deployment guide](deploy/azure/README.md)
- [Rules for contributors and coding agents](AGENTS.md)

## License

Packboat is available under the [MIT license](LICENSE). Copyright 2026 Valence Works. Some screenshots under `docs/` show other products or earlier artwork that is no longer in the app. The license does not cover those products or that artwork.

The published images list their .NET and web packages, with the licenses, in `/app/THIRD-PARTY-NOTICES.txt`. The licenses of other programs in an image, such as Pulumi and Docker, are in `/usr/share/doc`. `packboat licenses` shows those of the command. The .NET tests fail when Packboat uses a .NET or web package whose license nobody has checked, and the image build stops when code inside those programs has no license or one such as the GPL.
