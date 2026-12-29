# Write a Packboat template

Write one YAML file that Packboat can turn into a running application. Ask me which program I want if I haven't said so. Answer with the file and a short list of what you could not verify.

## Work like this

1. Read the official documentation of the program for running it in a container. Use its official image, or say that there is none.
2. Take a released version as the tag. Never use `latest`. Add `@sha256:…` only if you looked the digest up.
3. Find out which port it listens on, which path answers when it is ready, which folder it keeps files in, and which settings it needs.
4. Give every setting a default that works, and leave a setting empty when only the person who installs it can know the value. Explain each empty setting and each secret under `ask`.
5. Never write a password, key or token in the file. List its setting under `secrets`.
6. Check for a first administrator or a default password. The site can be public, so ask for that password as a secret. Tell me when the program can't do that.

## Example

```yaml
packboat: 1
name: Webshop
template:
  summary: A webshop with a PostgreSQL database.
  category: Shops
  website: https://webshop.example
  ask:
    web:
      Shop__Name: The name that visitors see.
      Shop__AdminPassword: The password of the first administrator. Use at least 12 characters.
services:
  web:
    image: ghcr.io/acme/webshop:2.3.0
    port: 8080
    path: /
    health: /health
    folder: /app/data
    settings:
      Shop__Currency: EUR
      Shop__Name:
    secrets: [Shop__AdminPassword]
    connections:
      Search__Url: {to: search, as: http}
    database: {server: shop-db, name: shop, prefix: DB_, connection: ConnectionStrings__Shop}
  search:
    image: ghcr.io/acme/search:1.8.2
    port: 7700
needs:
  shop-db: postgresql
```

## The format

- `packboat: 1`, `name` and `services` are required. Use no other names than the ones here.
- **`template`**: `summary` has up to 200 characters, `category` up to 40, and `website` starts with `https://`. Under `ask`, name a service, then a setting without a default or a secret, and explain it in one sentence of up to 300 characters.
- **`services`**: 1 to 32 services and databases together. The name of a service or a database server has up to 48 lowercase letters, digits and hyphens. It starts with a letter and doesn't end with a hyphen.
- **`image`** is the registry, the name and the tag. Without a registry it is Docker Hub.
- **`port`** is the port in the container. Leave it out for a program that nobody connects to.
- **`path`** is the first page. Leave out `path` and `health` for a program that doesn't speak HTTP.
- **`health`** is a path that answers 200 when the service is ready. It has no `?` or `#`.
- **`address`** names one of the `settings` for the complete public address of the service, such as `https://web.example`, without a slash at the end. Use it when the program puts its own address in links, redirects or mails. Give that setting `""` as its value: Packboat fills it in when it knows the address.
- **`folder`** is one folder whose files are kept, such as `/app/data`. No part of it starts with a dot. Don't put the files of SQLite or another database in it when the program can use PostgreSQL, because an update runs the old and the new version at the same time.
- **`user`** and **`restart`** (`always`, `on-failure` or `never`) are seldom needed.
- **`command`** replaces what the image starts with, but not its entrypoint. Write a list with one part per item, such as `[n8n, worker]`. Leave it out when the image already does the right thing. Only a shell fills in a setting: `[sh, -c, 'exec server --key "$KEY"']`. Never write a secret in it.
- **`settings`** are environment variables with letters, digits and underscores in their names. A name doesn't start with a digit. A value is one line of up to 2048 characters. Nothing after the colon means that somebody has to fill it in. Write `""` for an empty text.
- **`secrets`** is a list of names, without values. Somebody types them when they deploy.
- **`passwords`** lists passwords that Packboat makes, for programs that sign in to each other or need a random key. Then write `secrets` as names with the password that each gets: `secrets: {REDIS_PASSWORD: cache, AdminPassword: }` with `passwords: [cache]`. Nothing after the colon means that somebody types it. Nobody can see a made password, so never use one for a person who signs in. Its name has lowercase letters, digits and hyphens, and the password is 48 letters and digits long.
- **`connections`**: the setting that gets an address, the service it goes `to`, and `as`: `http` for a complete address, or `host`, `port`, `host-port`, `https` or `tcp`. Services can't refer to each other in a circle.
- **`database`** gives a service a database of its own. `server` is a name under `needs`, and `name` is the database: up to 24 lowercase letters, digits and underscores, starting with a letter. The settings `HOST`, `DATABASE`, `USER` and `PASSWORD` start with the `prefix`. With PostgreSQL, `connection` names a setting that gets a complete .NET connection string. When the program reads other names, write `into` instead of `prefix`, such as `into: {url: DATABASE_URL}` or `into: {host: DB_ADDR, name: DB_NAME, user: DB_USER, password: DB_PASSWORD}`. Name only what the program reads. `url` is for PostgreSQL and starts with `postgresql://`. Use the separate names for a program that only knows `postgres://`, such as Grafana.
- **`needs`** lists database servers: `postgresql` or `mongodb`. Never add a database as a service when one of these fits.
- A service can have at most 24 settings, including secrets, connections and the ones of its database.

## What Packboat can't do yet

Say so, and don't work around it, when the program needs another entrypoint than the one in its image, more than one kept folder in a service, a file that has to exist before it starts, or extra rights on the server.
