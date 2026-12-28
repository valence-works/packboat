# 0029 · Infrastructure through the API

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the sixth step of. [How to use it](../../public-api.md#connect-azure).

## Logins for Azure

- **A login that a program sends is in the database, encrypted.** It has the same encryption and the same key as the passwords of registries and feeds. A login from `packboat azure connect` stays in a file on the server.
- **The configuration of the server wins.** What is in there can't be changed through the API, because the next restart would undo that.
- **A saved login always has its own secret.** Only the server can say that Packboat works as the machine that it runs on. Otherwise a program could borrow the rights of that machine.
- **One login for each resource group.** Azure roles, Key Vault access and approved plans belong to the login that made them. So a connection can get a new secret, but not another login.
- **Packboat asks Azure before it saves.** The mistakes that people make, such as a missing role, are then clear at once, and not halfway a new environment.
- **`packboat status` and the check after a restore don't look at these logins.** `packboat status` and `packboat restore` work from the files on the server, also when the database can't be read.
