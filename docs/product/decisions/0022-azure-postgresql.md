# 0022 · One private PostgreSQL server per environment, one database per service

25 December 2026. Owner approved the design. Extends [Azure environments](0020-azure-environments.md) and the [Azure rollout](0021-azure-rollout.md).

## Decision

An owner adds a PostgreSQL server when they create an environment, or later to one that is ready. Environments from before Packboat had file storage in Azure can't get one, because their network would have to change. The applications in that environment share the server. Each service that needs PostgreSQL gets a database of its own and a login that can't open the database of another service, the same as on a local Docker target.

    Environments → Add PostgreSQL → the plan, and what it costs → Approve and create
    Applications → application → Deploy → Azure environment → "Uses its own PostgreSQL database …" → Deploy
      The database and login exist → services start → visitors move

- **Pulumi creates the server** with its subnet, private DNS zone and setup identity. The plan only adds resources, so running applications notice nothing. If it fails and the owner stops trying, the environment stays as it was.
- **The rollout creates databases and logins.** Only the environment's own network reaches the server, so a short Container Apps job does this before the first service starts. The job is deleted afterwards. It is skipped when the serving version already uses the same databases.
- **The setup identity administers the server through Microsoft Entra.** Only the job gets it. Applications never do.
- **Packboat makes up the password of each login** and writes it straight to the environment's Key Vault. Nobody types it or sees it.
- **Passwords have to be allowed, because most images support nothing else.** Azure then demands an administrator with a password too. Packboat generates one after Pulumi is done, sends it to Azure and forgets it. It never reaches Pulumi's plan or state, the database or a log.

The approved design said one database per application. It became one per service, because the composer already promises each service a private database and two services could otherwise create the same table.

## Consequences

- A service finds its database through settings with the prefix that was chosen in the composer: `HOST`, `DATABASE` and `USER`, and the secret `PASSWORD`.
- A program that reads one complete connection string, such as Orchard Core, names the setting for it in the connection. The value is a secret in the format of Npgsql. MongoDB doesn't offer it.
- Packboat keeps a password when the settings get other names, and when an application is removed and deployed again. Only a service that skips its database for a version gets a new password afterwards. The serving version still signs in with it, and a program may have saved it: Orchard Core writes its connection string to its own files during setup and never reads the setting again.
- The connection must be encrypted. Clients that use TLS when the server offers it, such as Npgsql and libpq, need no setting.
- Renaming an application keeps its databases. Removing it keeps them too, and Packboat never deletes one.
- A rollback doesn't undo changes to tables. Azure keeps backups for 7 days and restores them to a new server, which is work for an administrator.
- One server can go down for all applications of its environment. There is no standby server.
- MongoDB is refused in the review. Azure's own service for it behaves differently from the image.
- Azure bills the server for as long as it exists. Packboat always asks for the smallest size (Standard_B1ms, 32 GB). Azure refuses that size for some subscriptions in some regions, and only says so after a minute. Its list of sizes doesn't predict it, so the plan says that it can happen before somebody approves it. The page then shows Azure's reason, and the way out is a cloud connection in another region. The network of the server exists by then, so the same environment can't continue without PostgreSQL. A new one with another name can. Choosing a size comes later.
- The server is in the same region as the environment, so a query doesn't cross regions.

## Evidence

`AzureEnvironmentTests.cs` adds a server to an existing environment with the real Pulumi engine against a simulated Azure, including a refused step, and checks that nothing existing is written. `AzureApplicationTests.cs` covers the job, a job that fails and the password change. The script `create-databases.sh` ran twice against PostgreSQL 17 with a login that isn't a superuser: a login can't open another service's database, and a second run only replaces the password. `--azure-environment` runs both journeys in the browser.

`AzureApplicationProof` ran this in a real subscription in North Europe on 25 December 2026, in 35 minutes. Adding the server to an existing environment took 7 minutes, created 6 resources and left the other 12 alone. Grafana created its tables in the new database, and its health check asks that database. Preparing a database took about a minute, and an update or a rollback needed no preparation. A file stayed the same after an update, a rollback, and a removal with a new deployment. A visitor made 1280 requests during the update, a broken update and the rollback, and none failed. The server has no public access, and the storage account refused a request from outside the network. That run also showed that Packboat never removed its old file snapshots. `AzureSnapshotProof` proved the fix there. The other fixes came from the review afterwards and ran against the simulated Azure only.
