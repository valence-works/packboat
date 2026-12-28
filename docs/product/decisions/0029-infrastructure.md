# 0029 · Infrastructure through the API

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the sixth step of. [How to use it](../../public-api.md#connect-azure).

## Logins for Azure

- **A login that a program sends is in the database, encrypted.** It has the same encryption and the same key as the passwords of registries and feeds. A login from `packboat azure connect` stays in a file on the server.
- **The configuration of the server wins.** What is in there can't be changed through the API, because the next restart would undo that.
- **A saved login always has its own secret.** Only the server can say that Packboat works as the machine that it runs on. Otherwise a program could borrow the rights of that machine.
- **One login for each resource group.** Azure roles, Key Vault access and approved plans belong to the login that made them. So a connection can get a new secret, but not another login.
- **Packboat asks Azure before it saves.** The mistakes that people make, such as a missing role, are then clear at once, and not halfway a new environment.
- **`packboat status` and the check after a restore don't look at these logins.** `packboat status` and `packboat restore` work from the files on the server, also when the database can't be read.

## Environments and registries in Azure

- **A program gets the same plan as a person in the portal**, and the same worker does the work. `approve` only says yes in advance.
- **Saying yes in advance is safe enough for a script**, because a plan that changes or deletes something is always refused. What is left is the bill, and that is why it isn't the default.
- **The name belongs to the request, not to what comes out of it.** So sending it again finds the same change, also when it failed halfway. Nobody gets two environments because a pipeline ran twice. After a failure, the name stays with the connection and the place in Azure of the first request, because Azure can already have a part of it. Only giving up lets go of that.
- **`/azure-registries` creates a registry and `/registries` adds one that exists.** They need other fields and give another answer, so one address would need a page of exceptions.
- **Deleting isn't part of this.** It can destroy databases, so it gets a design of its own.

## Feeds, registries and projects

- **Sending again only gives a new login.** An address that could change would send the packages or images of every project to another place, at once and without a warning.
- **A project only changes where the request says so.** A pipeline that sets the feed then doesn't undo the title that somebody gave it in the portal.
- **A program sends the address of a base image**, and not the name that the portal has for it. Packboat adds it to that list when it isn't there yet and the key has `infrastructure:manage`. Everybody chooses from that list, so a key for one project can't change it.
- **A key with a limit can change its projects, but not make others.** A new project would be outside its limit.
- **A program can't give two projects the same repository.** One of them would replace the `stable` tag of the other. The portal still allows it, and such projects keep working. Packboat only compares the projects of one organization. Otherwise the answer would say what another organization has, and somebody could keep a repository from its owner by naming it first.
- **Automatic builds are the same ones as in the portal.** They still don't publish their image, because a person looks first at what changed along.
