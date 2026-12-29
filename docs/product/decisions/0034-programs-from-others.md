# 0034 · Programs that other people made

29 December 2026. Owner approved this as step 2 of the [design of templates and the shared gallery](https://claude.ai/artifact/X7jiMCFbQG6xw7rKvPNWu5). Programs that a team writes itself can read the settings that Packboat gives. A program from somebody else reads its own, and its image can be in any registry. [The format](../../application-file.md).

## Images

- **One switch opens the public registries that most programs use**: Docker Hub, quay.io, ghcr.io and Microsoft's. It is the setting that opened Docker Hub before, `Oci:PublicDockerHub`. Somebody who trusts strangers' images from one of them has no reason to refuse the others.
- **An image source of the operator for one of those registries replaces the public one**, so a limit to some repositories stays a limit. Docker Hub is only replaced by a source with the key `docker-hub`, because the databases of Packboat come from there.

## Settings of a database

- **`into` names each setting, and `prefix` stays for four names that belong together.** A file has one of the two.
- **`url` is `postgresql://…`**, which Go, Node.js and Python programs read. In Azure it asks for an encrypted connection. MongoDB has no `url` until a program needs one.
- **Packboat always stores the `url` in Key Vault, also when nobody asks for it.** Nobody can read a password back, so it can't be made later. A database from before this has none, and Packboat says so instead of making a new password, because the version that serves still uses the old one.
- **The host of a shared server can only be changed for a service that gets the host by itself.** A `url` contains the password too, and Packboat doesn't keep that on a local server.
- **Kubernetes refuses `into`.** The operator there makes the login, under fixed names.

## Start command

- **`command` replaces the command of an image and never its entrypoint**, as in Docker Compose. The entrypoint of official images prepares folders and users, and a file that worked with Compose keeps working. In Azure these are the `args` of the container.
- **It is a list, not one line of text.** Compose also splits a text as a shell would, and people get that wrong with quotes.
- **It is on for an organization that may use all of Docker Hub, quay.io or ghcr.io.** There it adds nothing, because anybody can put a program in an image and publish it. Only Microsoft can do that at mcr.microsoft.com, so that one doesn't count. Where an operator chose the images, also with own sources that replace the public ones, it does add something, so it's off until `Oci:Commands` allows it. The runner checks this too, and it holds for going back to an earlier version. When the operator turns this off, an application that already runs keeps its command. On local Docker it also keeps it with a new setting or password. In Azure those take a new deployment, which is refused.
- **Kubernetes refuses it** until somebody needs it there.

## Passwords that Packboat makes

- **A setting names a password, and settings with the same name share it.** The file lists the names under `passwords` too, so a typing mistake doesn't silently become a second password.
- **It never changes by itself.** Programs such as RabbitMQ and n8n store it in their files on the first start. So a rollback, a removal and a version without it all keep it. There is no button to replace it until somebody needs one, because only the program knows how.
- **In Azure it is one secret in the Key Vault**, and each release remembers its address, like the password of a database.
- **On a local server nothing is stored for each password.** The runner has one random key for each environment and derives the password from it, the application and the name. The portal never gets it. If that key is there but can't be read, Packboat refuses to deploy instead of making another one.
- **It isn't for people.** Nobody can look it up, so a first administrator still needs a secret that somebody types.

## Public address

- **`address` names a setting, and Packboat only fills it in when it's empty.** So one rule covers a domain of your own, another proxy and a program that somebody set up earlier: a value that a person wrote never changes.
- **It has to be one of the `settings`**, unlike the setting of a connection. Otherwise an environment couldn't give it another value.
- **Only Azure fills it in.** There Packboat knows the address before the first start. Without this, somebody had to deploy, read the address and deploy again, and until then Keycloak believed the address that a visitor made up.
- **It has no slash at the end**, as Keycloak wants it. Grafana and n8n add one themselves.
- **A template never takes along the address of the application that it was made from.**
