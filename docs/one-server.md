# Install Packboat on one server

For a team that runs its own Packboat. It takes one Linux server that is always on. The applications that you deploy run in Azure, not on this server.

## What you need

- A server with Ubuntu 24.04 on an x64 processor, 4 processor cores, 8 GB of memory and an 80 GB SSD.
- [Docker](https://docs.docker.com/engine/install/ubuntu/) 28 or newer on that server.
- A name for Packboat, such as `packboat.example.com`, in one of these two forms:
  - **Open to the internet.** Point the name to the server, and open ports 80 and 443. Packboat gets its own certificate.
  - **Private.** Something in front of the server supplies HTTPS. With Tailscale, that is `sudo tailscale serve --bg 8080`, and the name is the one that Tailscale gives your server.
- An authenticator app on your phone, when you use the included Keycloak.
- A place for backups outside this server, in one of these forms. Make the container, bucket or folder first.

  | Place | What you enter |
  | --- | --- |
  | Azure Blob Storage | `azure:account/container` and an access key of the storage account |
  | S3 storage, also from other providers than Amazon | `s3:https://address/bucket` and an access key |
  | Another server or a NAS, over SFTP | `sftp:user@server:/folder`. Packboat makes its own key and shows the line for `authorized_keys`. With another port: `sftp://user@server:2222//folder` |

Don't share the server with programs that you don't trust. Packboat controls Docker, which equals full control of the server.

## Install

```sh
curl -fsSLO https://github.com/valence-works/packboat/releases/latest/download/packboat &&
curl -fsSL https://github.com/valence-works/packboat/releases/latest/download/packboat.sha256 | sha256sum --check &&
chmod +x packboat &&
sudo ./packboat install
```

It asks for the name of your Packboat, your organization, [who signs people in](#who-signs-people-in), your name, your email address and where backups go. It takes about three minutes. At the end it prints two things:

- **A one-time password.** Open the address, sign in, choose a password and add the authenticator app. With another choice for signing in, you get a link or the command for a key instead.
- **The recovery sheet.** Keep it outside the server, such as in a password manager. Without it, nobody can restore a backup.

If the installation stops halfway, run `sudo ./packboat install` again. It continues with the same passwords and keys, and your last answers count. If it says that Packboat is already installed, only the end was cut short. `sudo ./packboat status` checks the address again, and `sudo ./packboat backup` sets up the hourly backups. If you didn't choose a place for them yet, add `--to` and the place. If you missed the one-time password, `sudo packboat user reset <email>` gives you a new one. If you missed the link for the owner, `sudo packboat user invite <email>` makes another. If you missed the recovery sheet, `sudo packboat backup --sheet` shows it again.

## Who signs people in

You choose this when you install Packboat, and can't change it later yet. A script passes it as `--sign-in`.

| Choice | What you get |
| --- | --- |
| `keycloak` | Packboat brings its own Keycloak, with accounts and an authenticator app for everyone. This is the normal choice, also without `--sign-in` when nobody can answer questions, such as in a pipeline. |
| `provider` | People sign in with your own OpenID Connect provider, such as Microsoft Entra or Auth0. |
| `nobody` | Packboat has no website. Programs use [the API](public-api.md) with a key. |

**For `provider`**, first register Packboat there. The installation shows the two addresses to allow, and asks for the address of the provider, the client ID and the client secret. A script passes `--provider`, `--client-id` and the environment variable `PACKBOAT_CLIENT_SECRET`. For what Entra needs, and for a provider that says differently that an email address was checked, see [signing in](sign-in.md#settings). At the end you get a link instead of a password. Open it and sign in with your email address, and you own the organization. If it didn't work within seven days, `sudo packboat user invite <email>` makes a new one.

When the client secret expires, nobody can sign in. Make a new one at your provider in time, and run `sudo packboat provider`. That command also corrects a mistake, for example with `--client-id`. With another provider, or another registration at Entra, everyone gets another ID and is a stranger to Packboat. Then let an owner in with `sudo packboat user invite <email>`.

**For `nobody`**, make the first key after the installation:

```sh
sudo packboat key create --name first-key
```

## Connect Azure

Applications run in your Azure subscription. Packboat gets a login of its own, which can only work in one resource group.

1. Run `sudo packboat azure connect`. It shows a short script.
2. Open [Azure Cloud Shell](https://shell.azure.com) as someone who may create logins and give access in the subscription, which is usually an owner. Paste the script. You can change the resource group and the region in its first two lines. A resource group that already exists keeps its own region, and Packboat creates everything there.
3. Enter the login and the secret that the script shows at the end.

Packboat tries the login before it saves it. Then create a container registry under **Settings** and an environment under **Environments**, both in the browser. An environment costs money, also without applications. The plan shows what Azure gets before anything is created.

- **What the login can do.** In that resource group it has the role Contributor. It can also give access there, but only with five roles: read or write secrets in a Key Vault, and pull or push images. The rest of your subscription stays closed to it.
- **Where it is.** In `/opt/packboat/azure.env`, which only root can read. The website and the worker get it. The program that builds images doesn't.
- **Every year** the secret expires. Applications keep running, but Packboat can't change them until you run `sudo packboat azure connect` again. `packboat status` checks the login.
- **More resource groups.** Run the command again with another login. You choose between them when you create something.
- **Without the server.** A program can [connect Azure through the API](public-api.md#connect-azure) instead.

Then build an image under **Build**, publish it to the registry, and put it in an application under **Applications**. An application can use the images in the registries under **Settings**, and public images from Docker Hub, quay.io, ghcr.io and mcr.microsoft.com.

An environment gets pull access to the registries in its own resource group. For another Azure registry, [give it that access yourself](../deploy/azure/README.md#create-environments-for-composed-applications).

## Commands

The installation puts the command in `/usr/local/bin`, so from then on it works everywhere.

| Command | What it does |
| --- | --- |
| `sudo packboat status` | Shows whether everything runs, the free disk space and whether a newer release exists. It exits with 1 when something on this server is wrong. The worker is off for a moment during a backup, and that doesn't count. It can't see whether a proxy in front of it works. |
| `sudo packboat azure connect` | Lets Packboat work in a resource group in Azure, or gives its login a new secret. A script passes `--login` and the environment variable `PACKBOAT_AZURE_SECRET`. |
| `sudo packboat update` | Installs the newest release. |
| `sudo packboat user add <email>` | Creates a sign-in with a one-time password, in the included Keycloak. An owner then invites that person in Packboat. |
| `sudo packboat user invite <email>` | Makes a link with which someone who can sign in becomes an owner, also someone who is a member already. For the first owner at your own provider, and for when no owner can get in any more. |
| `sudo packboat user reset <email>` | Gives someone who lost their password or phone a new one-time password. They add an authenticator app again. Every browser where they are signed in has to sign in again, so this also stops a thief. It takes about a minute, and nobody can sign in meanwhile. |
| `sudo packboat provider` | Gives Packboat a new client secret for your own sign-in provider, or changes its other settings. |
| `sudo packboat key create` | Makes a key with which a program can use the [API](public-api.md), and shows it once. `sudo packboat key list` shows the keys without their secret, and `sudo packboat key revoke <name>` stops one at once. With [more organizations](access.md#more-organizations), say which one with `--organization`. |
| `sudo packboat backup` | Makes a backup now. `--to <place>` changes the place, `--sheet` shows the recovery sheet again, and `--notify <address>` calls a web address after every good backup. |
| `sudo packboat restore` | Brings Packboat back on an empty server. |
| `sudo packboat address <name>` | Moves Packboat to another name. Everyone keeps their account and their role. A provider of your own first has to allow the new addresses. |
| `packboat licenses` | Shows the licenses of the software in the command itself. Each image has its own in `/app/THIRD-PARTY-NOTICES.txt` and `/usr/share/doc`. |

The command manages the installation only. Applications are managed in the browser, or by a program with [the API](public-api.md). [A script](../samples/headless/README.md) can do both, from an empty server to an application.

## Update

`packboat status` says when there is a newer release. Install it with `sudo packboat update`. It takes these steps:

1. It downloads the new command, makes a backup and downloads the new images. Packboat stays up meanwhile.
2. It stops Packboat, copies its databases on the server itself, and starts the new release. That usually takes one or two minutes. Your applications in Azure keep running.
3. The website opens again when everything else works. If the new release doesn't get that far, the current one comes back with that copy, so nothing is lost.

If the server stops in the middle of this, run `sudo packboat update` again. It goes back to how it was before the update, or finishes the update when the new release had already started. If the new release can't start then, `sudo packboat update --go-back` brings back the old one. What changed in Packboat since the update is lost then, so that is never done without asking you.

An update replaces `compose.yaml`, `Caddyfile` and `realm.json`. A release can't go back to an older one later, because older ones can't read its data. For that, restore a backup from before the update. Updates of Ubuntu and Docker are up to you.

## Backups

Packboat makes a backup every hour. It keeps one for each of the last 24 hours, 14 days and 8 weeks. They are encrypted before they leave the server. The website stays up during a backup. A deployment that is going on finishes first, and new ones wait a few seconds.

**In a backup:** everything you made in Packboat, its record of what exists in Azure, the accounts of all people, uploaded packages, build plans and logs, and all keys and settings.

**Not in a backup:**

- The data of your applications. It stays in Azure, and a restored Packboat doesn't change it. Azure backs up the databases itself, and files get a snapshot before every update.
- Images that were built but not published. Build those again.
- The certificate. A new server gets its own.

Owners see a warning under **Settings** when there is no backup, or when the last one is older than a day. That warning is gone when the whole server is gone. To hear about that too, make a check at a monitoring service such as healthchecks.io, and pass its address: `sudo packboat backup --notify https://...`

Whoever controls the server can also delete the backups. Turn on versioning or soft delete at the place where they are, so a deleted backup can be brought back.

## Restore on another server

1. Turn the old server off for good. Two Packboats that manage the same applications work against each other.
2. Prepare an empty server, and download the `packboat` command of the release that made the backup. If you take another one, it names the right one.
3. Point the name of your Packboat to the new server. To use another name, add `--address <name>`.
4. Run `sudo ./packboat restore`, and enter what is on the recovery sheet. It takes a few minutes, and longer with many packages and builds. With SFTP, the new server has a new key. The first attempt shows the line for `authorized_keys`. Add it, and run the command again.

Everyone signs in like before. What happened after the backup is not in it:

- A deployment that was going on is marked as failed. Check it, and start it again.
- An application that was updated after the backup asks for a new review, and you choose **Replace** there. Packboat doesn't overwrite it by itself.
- A password that [Packboat made](application-file.md#a-password-that-packboat-makes) in Azure after the backup is unknown. The next deployment makes a new one. A program that keeps the old one in its files or database then stops signing in. The old value is still an earlier version of that secret in the Key Vault.
- A key for the API that was revoked after the backup works again. The command lists all keys that work, so you can revoke it again.
- What was made in Azure after the backup keeps running, and costs money, but Packboat doesn't know about it. The command shows a list, for the resource groups that Packboat was connected to when the backup was made. Delete in Azure what you don't need.

If a restore stops halfway, run it again. It starts over. When only its very end was cut short, it says so instead, with the command that opens Packboat.

## What is where

Everything is in `/opt/packboat`: a readable `compose.yaml`, the settings and passwords in `.env`, the logins for Azure in `azure.env`, and the data in `data`. Only root can open that folder. `.env` holds the key that protects your registry and feed credentials. Without a backup, that is the only copy. Put changes of your own in `compose.override.yaml`, because an update replaces the other files.

Once a day Packboat removes the archives of images that are in a registry. An image that nobody published yet stays, and takes a few hundred megabytes.

To see what a service reports, run `sudo docker compose --project-directory /opt/packboat logs worker`.
