# The application file

Packboat can show an application as YAML. Open a saved version or **Compose application** and choose **Code**. The canvas and the file show the same design, so you can switch between them and save from either one. Programs can send the same file to [the API](public-api.md), also as JSON. There, `null` for an optional part is the same as leaving it out, and `null` for a setting means that it has no default.

```yaml
packboat: 1
name: Webshop
services:
  web:
    image: ghcr.io/acme/webshop-web:2.3.0
    port: 8080
    health: /health
    settings:
      ASPNETCORE_ENVIRONMENT: Production
      Shop__Currency: EUR
    connections:
      Services__Api: {to: api, as: http}
  api:
    image: ghcr.io/acme/webshop-api:2.3.0
    port: 8080
    health: /health
    settings:
      Payments__MerchantId:      # no default: every environment must fill it in
    secrets: [Payments__ApiKey]
    database: {server: orders-db, name: orders, prefix: ORDERS_, connection: ConnectionStrings__Orders}
needs:
  orders-db: postgresql
```

| Name | Meaning |
| --- | --- |
| `image` | Registry, name and tag. Without a registry it is Docker Hub, and without a tag `latest`. Packboat looks the tag up and adds the exact `@sha256:…`. To take a newer image, change the tag and remove the digest. |
| `port` | The port the container listens on. Leave it out for a worker. |
| `path` | The first page of an HTTP service. A service with a port and without `path` or `health` uses plain TCP. |
| `health` | The path that answers when the service is ready. It makes the service HTTP, with `/` as its path. |
| `folder` | A folder whose files are kept. |
| `user` | The user in the container, if it isn’t the one of the image. |
| `restart` | `always`, `on-failure` or `never`. The default is `always`. |
| `settings` | Names with their default. Nothing after the colon means no default. Write `""` for empty text. |
| `secrets` | Names only. You supply the values when you deploy. |
| `connections` | The setting that receives the address, the service it points `to`, and the form it is written `as`: `http`, `https`, `tcp`, `host`, `port` or `host-port`. `port` is only needed when it isn’t the port of that service. |
| `database` | The `server` under `needs`, the `name` of the database, and the `prefix` of the four settings that receive it: `HOST`, `DATABASE`, `USER` and `PASSWORD`. With PostgreSQL, `connection` names a setting that receives the complete .NET connection string. |
| `needs` | The databases that the application needs: `postgresql` or `mongodb`. |

Packboat refuses a name it doesn’t know and says on which line it is. Values stay as you type them, so `1.10` doesn’t become `1.1`. Comments are not kept.

## The file of an environment

Open **Applications → Environment values** and choose **Edit as file**.

```yaml
packboat: 1
app: Webshop
environment: Production
services:
  web:
    copies: 2
  api:
    copies: 3
    size: {cpu: 1, memory: 2Gi}
    settings:
      Payments__MerchantId: live-9002
```

It can only fill in settings that the application has. What you leave out uses the default. `copies` and `size` [apply in Azure](guide.md#run-an-application-in-azure). **Apply** fills in the column, and nothing changes until you save it. The `app` and `environment` lines have to match, so the values of Staging can’t end up in Production by accident.
