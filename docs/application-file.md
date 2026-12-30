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
| `path` | The first page of an HTTP service, such as `/` or `/shop`. **Open app** goes there. An application that Packboat 0.2.0 deployed to Azure opens at `/` until you deploy it again. A service with a port and without `path` or `health` uses plain TCP. |
| `health` | The path that answers when the service is ready. It makes the service HTTP, with `/` as its path. |
| `address` | The setting that receives the [public address](#a-program-that-has-to-know-its-own-address) of this service. |
| `folder` | A folder whose files are kept. |
| `user` | The user in the container, if it isn’t the one of the image. |
| `command` | What the container [starts with](#another-start-command), if it isn’t what the image says. A list, such as `[n8n, worker]`. |
| `restart` | `always`, `on-failure` or `never`. The default is `always`. |
| `settings` | Names with their default. Nothing after the colon means no default. Write `""` for empty text. |
| `secrets` | Names only. You supply the values when you deploy, unless [Packboat makes one](#a-password-that-packboat-makes). |
| `passwords` | Names of the [passwords that Packboat makes](#a-password-that-packboat-makes). |
| `connections` | The setting that receives the address, the service it points `to`, and the form it is written `as`: `http`, `https`, `tcp`, `host`, `port` or `host-port`. `port` is only needed when it isn’t the port of that service. |
| `database` | The `server` under `needs`, the `name` of the database, and the `prefix` of the four settings that receive it: `HOST`, `DATABASE`, `USER` and `PASSWORD`. With PostgreSQL, `connection` names a setting that receives the complete .NET connection string. A program with other names uses [`into`](#a-program-with-its-own-database-settings) instead of `prefix`. |
| `needs` | The databases that the application needs: `postgresql` or `mongodb`. |

Packboat refuses a name it doesn’t know and says on which line it is. Values stay as you type them, so `1.10` doesn’t become `1.1`. Comments are not kept.

## A program with its own database settings

Use `into` instead of `prefix`, and name the settings that the program reads.

```yaml
packboat: 1
name: Statistics
services:
  web:
    image: ghcr.io/acme/statistics:2.1
    port: 3000
    path: /
    database: {server: data, name: stats, into: {url: DATABASE_URL}}
  worker:
    image: ghcr.io/acme/statistics-worker:2.1
    database: {server: data, name: jobs, into: {host: DB_ADDR, name: DB_DATABASE, user: DB_USER, password: DB_PASSWORD}}
needs:
  data: postgresql
```

- **`host`, `name`, `user` and `password`** each get one part. Leave out what the program doesn’t read, but it needs the `password`, the `url` or `connection`.
- **`url` gets everything in one address**: `postgresql://user:password@host:5432/name`. Some programs, such as Grafana, only know `postgres://`. Give those the separate names. In Azure it ends in `?sslmode=require`, because the server there only accepts an encrypted connection. PostgreSQL only.
- **An application that already had a database in Azure before this existed can’t get a `url`.** Nobody can read its password back. The four separate names do work.
- **Kubernetes only offers a `prefix`.**

## A program that has to know its own address

Programs that send mails, redirect people or show webhooks need the address where visitors find them. Name the setting that they read, and leave its value empty.

```yaml
packboat: 1
name: Accounts
services:
  accounts:
    image: ghcr.io/acme/accounts:3.0
    port: 8080
    path: /
    address: PUBLIC_URL
    settings:
      PUBLIC_URL: ""
```

- **In Azure, Packboat fills in the address when the service is the public one**, such as `https://accounts-web-1a2b3c.example.azurecontainerapps.io`, without a slash at the end. The review shows it before you deploy.
- **A value of your own wins.** Fill it in under **Environment values** when visitors use a domain of your own or another proxy.
- **Everywhere else, and for a service that isn’t public, it stays empty.** Local Docker, Kubernetes and a web server of your own don’t fill it in.
- **It has to be an ordinary setting with a default** of a service that speaks HTTP, and each service can have one.

## Another start command

`command` works as in Docker Compose: it replaces what the image starts with, and the entrypoint of the image stays. Write it as a list with one part per item.

```yaml
packboat: 1
name: Cache
services:
  cache:
    image: redis:8.2
    port: 6379
    command: [redis-server, --maxmemory, 200mb]
```

- **Nothing fills in a setting for you.** The container gets the parts as they are. A program such as `sh` can read one: `[sh, -c, 'exec server --name "$NAME"']`. Don’t write `$(NAME)` with the name of a setting: Azure can put its value there, and local Docker doesn’t. For the same reason, don’t write `$$`.
- **Never write a password in it.** Everybody who may see the application can read the command. Put the password under `secrets` and let a shell read it, as above.
- **Unless your organization can use all of Docker Hub, quay.io or ghcr.io, it is off** until the operator [allows it](guide.md#deploy-an-existing-registry-image), because a command can run anything that an image holds.
- **Kubernetes and a [web server of your own](guide.md#bring-your-own-web-server) refuse it.**

## A password that Packboat makes

Programs often need a password only for each other. Name it under `passwords`, and give each service the setting that it reads.

```yaml
packboat: 1
name: Shop with a cache
services:
  cache:
    image: redis:8.2
    port: 6379
    command: [sh, -c, 'docker-entrypoint.sh redis-server --requirepass "$REDIS_PASSWORD"']
    secrets: {REDIS_PASSWORD: cache}
  web:
    image: ghcr.io/acme/shop:1.4
    port: 8080
    path: /
    connections: {Cache__Host: {to: cache, as: host}}
    secrets: {Cache__Password: cache, Payments__ApiKey: }
passwords: [cache]
```

- **`secrets` is a list, or names with the password that each gets.** Nothing after the colon, as for `Payments__ApiKey`, means that you supply it when you deploy.
- **Every environment has its own password**, of 48 letters and digits. It stays the same in every later version, also after the application was removed, because a program can have stored it in its files.
- **Nobody sees it.** In Azure it is in the Key Vault of the environment. On a local server Packboat derives it from a key that only its runner can read. So use it between programs, and ask for the password of a person as a secret.
- **It works for a saved version**, in Azure and in local Docker. Kubernetes and a web server of your own refuse it.
- **On a local server, keep the runner’s files and its keys together.** When the key of these passwords can’t be read any more, Packboat makes no new one by itself, because a program can still use the old password. Bring the files back, and check that the runner may read and write them. If that isn’t possible, delete the file that the log of the runner names. Every application in that environment that uses such a password then gets a new one. So remove all of them first, and give each one that keeps files a new volume name when you deploy it again. Their old data stays in the old volumes.

## A file as a template

Add a `template` part, and the same file starts new applications. Another Packboat reads it too, so this is how a template moves from your own computer to a server.

```yaml
packboat: 1
name: Blog
template:
  summary: A blog that you write in your browser.
  category: Websites
  website: https://blog.example
  ask:
    web:
      Title: What the blog is called.
      AdminPassword: Use at least 12 characters.
services:
  web:
    image: ghcr.io/acme/blog:2.0
    port: 8080
    settings:
      Color: blue
      Title:
    secrets: [AdminPassword]
```

| Name | Meaning |
| --- | --- |
| `summary` | What it is, in up to 200 characters. |
| `category` | What kind of thing it is, such as `Websites`, in up to 40 characters. |
| `website` | Where to read more. It starts with `https://` and has up to 300 characters. |
| `ask` | By service, what to tell people about a setting or a secret, in up to 300 characters. |

- **A setting without a default is a question**, also without a text under `ask`. What somebody leaves open, each environment fills in. A setting with a default isn’t asked.
- **A secret is asked when somebody deploys**, with the same text. The file never holds its value.
- **The digest counts.** A template gives the image that it was made with, also when the tag has moved since. Without a digest, people get what the tag refers to that day.
- **You can leave out all of this**, so any application file works as a template.
- **An application doesn’t keep this part.** Its own file is an ordinary one.

**Save as template** on the page of an application writes this file for you. You choose which settings it asks for and what it says about them. The other values go into the file. **Applications → Templates** takes a file from another Packboat, and so does [the API](public-api.md#use-a-template).

**+ Add template** next to the canvas puts one in the design that you have open. Packboat gives the new services free names, such as `redis-2`. When both need PostgreSQL, they can share the server in your design. Each program still gets its own database and account.

An AI can write one too. **Copy instructions for an AI** on that page copies [everything it has to know](../src/Web/src/templates/instructions.md). Read what it made before you use it, because Packboat checks the file and not the program.

Packboat comes with templates for Orchard Core, Elsa, n8n, Grafana, Keycloak, Redis and RabbitMQ. A template of your own with the same short name replaces one for your organization. Good to know:

- **Elsa** is for local Docker, because its official image only contains SQLite.
- **n8n, Grafana and Keycloak get their public address in Azure from Packboat.** With a domain of your own or on another server, fill it in under **Environment values** as `N8N_WEBHOOK_URL`, `GF_SERVER_ROOT_URL` or `KC_HOSTNAME`, starting with `https://`. Without it, webhooks and alerts link to the wrong place. For Keycloak it is about safety: without it, a visitor can choose the address in the links that it mails. An application that you made from one of these templates before 29 December 2026 lacks this. Fill the address in there, or add `address` to its file.
- **n8n** lets the first visitor make the owner account, so open it right after deploying. To close that gap, [let n8n make the owner](https://docs.n8n.io/deploy/host-n8n/configure-n8n/manage-settings-using-environment-variables) with `N8N_INSTANCE_OWNER_MANAGED_BY_ENV`, `N8N_INSTANCE_OWNER_EMAIL` and the secret `N8N_INSTANCE_OWNER_PASSWORD_HASH`, a bcrypt hash. It installs community nodes again at every start, which makes starting slower. In local Docker, open it with Chrome or Firefox, because n8n refuses Safari without HTTPS.
- **Grafana** loses plugins that you install in the browser at the next restart or update. List them in `GF_PLUGINS_PREINSTALL` instead.
- **Keycloak** needs 1 core and 2 GB to start in time. Choose that under **Environment values** before you deploy to Azure.
- **Redis and RabbitMQ keep nothing on a disk.** What is in them is gone after a restart or an update. To let another service sign in, add it to the application and give one of its secrets the same password: `redis` or `rabbitmq`. The user in RabbitMQ is `app`. When you use Redis as a cache, add `--maxmemory 700mb --maxmemory-policy allkeys-lru` to its start command, with a limit below the memory of the service. It then removes old entries instead of running out of memory.
- **Keep all five at one copy.** More copies don't know about each other, so Grafana would send every alert twice.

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
