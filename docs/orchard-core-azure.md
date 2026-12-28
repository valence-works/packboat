# Orchard Core on Azure

Runs the public Orchard Core image with a PostgreSQL database and a folder that outlives every version. Nobody has to click through its setup page. You need an [environment in Azure](product/decisions/0020-azure-environments.md) with a PostgreSQL server.

## Compose

Choose **Applications → Templates → Orchard Core**, answer the questions and deploy the application. The rest of this section is what the template fills in, for when you compose it by hand.

Add the image `orchardproject/orchardcore-cms-linux` from Docker Hub and pin a version. Then set:

| Field | Value |
| --- | --- |
| Access | HTTP |
| Container port | `80` |
| Open path | `/` |
| Readiness path | `/health/live` |
| Mount path | `/app/App_Data` |

Add a PostgreSQL database, connect the service to it, and enter this as **Connection string setting**:

    OrchardCore__OrchardCore_AutoSetup__Tenants__0__DatabaseConnectionString

Add these settings. The `…` stands for `OrchardCore__OrchardCore_AutoSetup__Tenants__0__`.

| Setting | Value |
| --- | --- |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true`, because Azure handles HTTPS in front of the site |
| `OrchardCore__Default__Features__0` | `OrchardCore.HealthChecks` |
| `OrchardCore__Default__Features__1` | `OrchardCore.AutoSetup` |
| `…AdminPassword` | A secret. It needs a capital, a small letter, a digit and a symbol. |
| `…ShellName` | `Default` |
| `…SiteName` | The name of the site |
| `…SiteTimeZone` | For example `Europe/Amsterdam` |
| `…AdminUsername`, `…AdminEmail` | The first administrator |
| `…DatabaseProvider` | `Postgres` |
| `…RecipeName` | `Blog` |

The first readiness check starts the setup, which takes a few seconds.

## Good to know

- Orchard Core uses the setup settings once. Change the site name and the password in its own admin pages afterwards.
- It writes its connection string, with the password, to that folder. Whoever can read that folder can read the database.
- An update runs beside the old version on the same database and files. A rollback changes the version and keeps the posts. A newer Orchard Core version may change the database in a way that an older one can't read, so read its release notes first.
