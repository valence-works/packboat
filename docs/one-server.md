# Install Packboat on one server

For a team that runs its own Packboat. It takes one Linux server that is always on. The applications that you deploy run in Azure, not on this server.

> The backup, the connection to Azure and the update command are [being built](product/decisions/0023-one-server.md). Until they are there, use this to try Packboat, and don't rely on it yet.

## What you need

- A server with Ubuntu 24.04 on an x64 processor, 4 processor cores, 8 GB of memory and an 80 GB SSD.
- [Docker](https://docs.docker.com/engine/install/ubuntu/) 28 or newer on that server.
- A name for Packboat, such as `packboat.example.com`, in one of these two forms:
  - **Open to the internet.** Point the name to the server, and open ports 80 and 443. Packboat gets its own certificate.
  - **Private.** Something in front of the server supplies HTTPS. With Tailscale, that is `sudo tailscale serve --bg 8080`, and the name is the one that Tailscale gives your server.
- An authenticator app on your phone.

Don't share the server with programs that you don't trust. Packboat controls Docker, which equals full control of the server.

## Install

```sh
curl -fsSLO https://github.com/valence-works/packboat/releases/latest/download/packboat &&
curl -fsSL https://github.com/valence-works/packboat/releases/latest/download/packboat.sha256 | sha256sum --check &&
sudo install packboat /usr/local/bin/ &&
sudo packboat install
```

It asks for the name of your Packboat, your organization, your name and your email address. When it's ready, it prints a one-time password. Open the address, sign in, choose a password and add the authenticator app.

If the installation stops halfway, run `sudo packboat install` again. It continues with the same passwords and keys, and your last answers count. If it says that Packboat is already installed, only the check of the address was cut short: `sudo packboat status` repeats it. If you missed the one-time password, `sudo packboat user reset <email>` gives you a new one.

## Commands

| Command | What it does |
| --- | --- |
| `sudo packboat status` | Shows whether everything runs, the free disk space and whether a newer release exists. It exits with 1 when something on this server is wrong. It can't see whether a proxy in front of it works. |
| `sudo packboat user add <email>` | Creates a sign-in with a one-time password. An owner then invites that person in Packboat. |
| `sudo packboat user reset <email>` | Gives someone who lost their password or phone a new one-time password. They add an authenticator app again. Every browser where they are signed in has to sign in again, so this also stops a thief. It takes about a minute, and nobody can sign in meanwhile. |
| `sudo packboat address <name>` | Moves Packboat to another name. Everyone keeps their account and their role. |
| `packboat licenses` | Shows the licenses of the software in the command itself. Each image has its own in `/app/THIRD-PARTY-NOTICES.txt` and `/usr/share/doc`. |

The command manages the installation only. Applications are managed in the browser.

## What is where

Everything is in `/opt/packboat`: a readable `compose.yaml`, the settings and passwords in `.env`, and the data in `data`. `.env` holds the only copy of the key that protects your registry and feed credentials. Put changes of your own in `compose.override.yaml`, because an update replaces the other files.

To see what a service reports, run `sudo docker compose --project-directory /opt/packboat logs worker`.
