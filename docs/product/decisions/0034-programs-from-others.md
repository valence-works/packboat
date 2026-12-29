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
