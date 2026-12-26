# 0023 · Packboat on one server

25 December 2026. Owner approved the [design](https://claude.ai/artifact/NaEqteeD9sTHcoSXJY7z7o) and its order. It includes Packboat's own backup and restore.

## Decision

A team installs its own Packboat on one Linux server (Ubuntu 24.04, x64) with a small .NET command, `packboat`. The command runs on the server, writes a readable Docker Compose file and manages the installation: install, update, back up, restore. It never manages applications. Those run in Azure, and people compose and deploy them in the browser.

- **One address.** Caddy serves Packboat and its sign-in service, Keycloak, on one HTTPS address. Keycloak lives under `/identity`, because the portal owns `/auth`.
- **SQLite** for Packboat, shared by the portal and the worker. Keycloak has its own PostgreSQL.
- **The runner only builds.** Outside Development it plans and builds images. It has no registry, no registry credentials and no routes that run an application.
- **The worker publishes** to every registry that Packboat supports, both the ones it made and the ones registered with a token. It holds the credentials.
- **An application can use every registry of its workspace.** An owner added it, so nobody has to allow it again on the server. In a registry that Packboat made, that is only the folder that Packboat may read. An operator who names it under `Oci:Sources` still decides which part is open. That needs `OrganizationId`, `Registry`, `RegistryId` and `Namespace`, and an invalid entry closes the registry. Only people who can change applications see these registries there. A development machine with a local runner keeps using the settings only, because that runner can't read the workspace. Public images come from Docker Hub.
- **An encrypted backup elsewhere**, every hour and before every update.

It is built in six pull requests: production mode, the first release, backup and restore, Azure, updates, then the installation page with the final proof.

## Settings for one server

| Setting | Program | Meaning |
| --- | --- | --- |
| `Identity:MetadataAddress` | Portal | Where the portal itself reaches Keycloak, such as `http://keycloak:8080/identity/realms/packboat/.well-known/openid-configuration`. `Identity:Authority` stays the public address, and people are recognized by it. |
| `Runner:PortalEndpoint` | Worker | Where the runner reaches the portal, such as `http://portal:8080/`. |
| `Runner:Endpoint` | Worker | Where the worker reaches the runner, such as `http://runner:8080/`. |
| `Portal:Namespace` | All three | `packboat` for a new installation. See below. |

`Identity:Authority` must be HTTPS. The three internal addresses may use HTTP only when the host is a container name without a dot, or this machine. Such a name doesn't exist on the internet. Anything else needs HTTPS, because tokens travel over it.

## The command

`packboat` is one file that contains the .NET runtime, so the server needs only Docker. It carries the Compose file, the Caddyfile and the settings of the sign-in service, and installs images of its own version. The [installation page](../../one-server.md) lists its commands.

- **Everything in `/opt/packboat`.** `.env` has the settings, passwords and keys. An installation that stops halfway continues with the same ones.
- **Two sources of HTTPS.** Caddy gets a certificate, or a proxy in front of the server has one, such as Tailscale Serve.
- **The administration of Keycloak stays inside the server.** Caddy forwards only the pages for signing in. The command uses Keycloak's own tool inside its container.
- **An authenticator app for everyone.** Without mail, someone who loses a password or phone needs `packboat user reset`. That also ends their open sessions: the portal remembers the moment, and refuses everyone who signed in as this person before it. That happens while the account is off, so a reset that stops halfway never leaves an account on with its old sessions. Keycloak restarts, because someone who only knows the password could otherwise finish a sign-in that they had begun, and add their own authenticator app.
- **People are recognized by the address of the sign-in service.** `packboat address` therefore changes it for all members too. It assumes that Keycloak is the only sign-in service this Packboat ever had.

## Backup and restore

- **Restic makes the backups.** It encrypts them on the server and stores only what changed. It runs in a container, so there is nothing else to install.
- **A systemd timer runs `packboat backup` every hour.** The command first waits for a deployment that is going on, then stops the worker, copies both databases, Pulumi's record and `.env`, and starts the worker again. These four have to fit together. Files of packages and builds never change, so they follow while Packboat works.
- **The recovery key opens the backup, so it also has to be somewhere else.** The recovery sheet holds it. `.env` is in the backup, with the key that protects saved credentials.
- **A backup only counts when it is complete.** It gets the version of its release as its last step, and a restore only shows those. The next run removes one that was interrupted.
- **Only the release that made a backup restores it.** An update follows after that.
- **A restore starts nothing by itself.** Work that was unfinished during the backup is marked as failed, because repeating it could undo what happened since. An application that was updated after the backup looks like one that somebody changed outside Packboat, so it already needs a review with **Replace**.
- **Rolling back Packboat never rolls back data of an application.** Those databases and files stay in Azure as they are.

- **Azure can have more than the backup knows.** A restore compares the tags in the resource group with the database, and lists the rest. Packboat doesn't take those over or delete them.

## Connection to Azure

- **A service principal with a secret, limited to one resource group.** A managed identity would need no secret, but it exists only on servers in Azure. The person makes the login with a script in Azure Cloud Shell, so Packboat never needs somebody's own Azure account.
- **It may give access, but only with five roles.** A condition on its role assignment sees to that.
- **The portal and the worker get it through `azure.env`.** The runner controls Docker and runs code from packages, so it doesn't.
- **The connection never changes, only its secret does.** An approved plan and an environment belong to the exact connection, so another login for the same resource group is refused.
- **Pull access is part of a deployment.** The worker gives the environment's identity read access to a registry in the same resource group, right before it starts the first app. New access can take minutes to work, so the worker tries a refused image again for six minutes.

## Updates

- **Every release updates to itself.** The installed command only downloads the newest one, checks its checksum and starts it. So the new release brings its own files, images and steps, and no release has to know a later one.
- **The way back is a copy on the server.** While everything is off, the command copies the databases of Packboat and Keycloak and Pulumi's record. That is exact and takes seconds. The backup elsewhere is for when the server itself breaks.
- **The copy says whether an update is finished.** It gets its final name when it is complete, and loses it when the new release works. A command that finds it goes back, or finishes the update when the new release had already started. That one may have run for days, so then only a person decides to go back. That decision is also written down, so an interruption doesn't start the new release again.
- **The worker starts when everything it needs works, and the website opens last.** The worker can change Azure, and going back can't undo that. Nobody can save something in a new release that is still going to be undone.
- **Nothing updates by itself.** Someone should be there when it happens.

## Names

An installation puts its name in front of repositories in registries, in Azure's access rules, in Pulumi state and in the session cookie. `Portal:Namespace` is `packboat` for new installations. An installation that sets nothing keeps `nuplane`, so its images, access rules and state still match. Never change the setting afterwards.

The code still uses Nuplane for namespaces, program files and the names of internal messages. Renaming those is a [separate item](../roadmap.md).

## Not included

Invitation mail. It needs a mail server, and the code that sends it expects Keycloak without `/identity` in its address. People get their account from `packboat user add`.

## Evidence

`dotnet test --project tests/Packboat.Tests` starts the runner in production mode and covers the internal addresses, the names in registries, access rules and Pulumi projects, and who publishes. Sending an image to a registry is not part of it. Before the design was approved, a throwaway setup ran all programs in production mode behind Caddy: signing in, backing up, deleting everything, restoring and signing in again worked.

`tests/one-server.mjs` installs Packboat with the released command and images, and uses it in a browser. [Testing](../../testing.md#packboat-on-one-server) says what it covers.
