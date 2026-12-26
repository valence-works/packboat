# 0026 · Keys and the API for programs

26 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the second step of. [How to use it](../../public-api.md).

## Decision

- **The API for programs is separate from the addresses that the portal's pages use.** It is at `/api/v1`, on the host next to the shell at `/api`. Those pages change with every release, and `/api/v1` only grows once the .NET SDK is 1.0. A test compares its description with [the recorded one](../../../tests/Packboat.Tests/Api/openapi.json).
- **A key opens only `/api/v1`, and the session of a browser doesn't open it.** So another website can't use somebody's session there, and no verification token is needed.
- **The permission is checked before the request is read**, by the same names as for people. An address that doesn't state one refuses everyone.
- **A key belongs to one organization.** There is no key for all of them, so a mistake or a thief stays inside one. The address doesn't name the organization, because the key already does.
- **A key is `packboat_` and 48 bytes:** its ID and 32 random ones. Packboat stores a SHA-256 hash of the random part. Nobody can guess 32 random bytes, so a slow hash as for passwords adds nothing and would slow down every request. The fixed start lets scanners find a key that ended up in a repository.
- **The last use is stored to the minute**, so that reading doesn't become writing.
- **The types of requests and answers are in [`src/Client`](../../../src/Client)**, which becomes the .NET SDK. The portal uses the same ones, so they can't drift apart.

## Choices that you might not expect

- **Only a key with `access:manage` can make a successor.** Otherwise somebody who steals the key of a pipeline could keep it alive forever.
- **Revoking a key leaves the keys that it made alone.** A program that replaces its own key would otherwise end its successor too.
- **`packboat key create` makes a key that can do everything**, unless you ask for less. Root on the server can already read the database.
- **Limiting a key to projects or environments** comes together with their short names, in the next pull request of this step.
