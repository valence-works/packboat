# 0026 · Keys and the API for programs

26 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the second and third step of. [How to use it](../../public-api.md).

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
- **A limit is checked in one place, before an address runs.** An address says with `{environment}` or `{project}` what it is about, so a new one can't forget the check. Only a list has to leave things out itself.
- **What a limited key can't reach gives `404`, not `403`.** Otherwise the key could find out which environments exist.
- **An empty list of environments is refused.** A script whose list turned out empty would otherwise get a key for all of them.
- **A limit refers to the environment itself, not to its name.** Making a new environment with the same name never opens it for an old key.
- **Short names are given out when a program first asks**, in one place. So the portal doesn't have to know them, and existing applications get one too. Of two applications with the same title, the oldest gets the name without a number.
- **Somebody who may only read sees no application file**, because it holds the settings. The portal does the same.

## Applications

- **The portal and the API share the code that saves, reviews and deploys.** They only differ in the form of the answer. The API reviews and deploys in one request, because a script has nobody to ask in between. `/check` is that review on its own.
- **Saving the same application again does nothing.** The comparison is on what the file means, with the exact image that each tag refers to now. Order means nothing. So a tag that got another image does make a new version.
- **A file without a short name goes to the application with the same title.** Packboat refuses when there are two, or when only the short form is the same. That is for somebody who tries it by hand. When the title changes elsewhere, a file with the old one can still make a new application, so a pipeline sends the short name.
- **The environment is part of the address of a deployment.** The limit of a key therefore holds for it without a check of its own.
- **A long change answers at once with something to follow**, instead of keeping the connection open. A rollout can take longer than a proxy allows.
- **A deployment is not skipped when the same version already runs.** Values of the environment or a secret can be new, and starting again can be the point.
- **A rollback names the change that it undoes, not a version.** The same version can be deployed twice, with another secret for example, and then a number says nothing.
- **A field that Packboat doesn't know is refused in requests.** A misspelled `version` would otherwise deploy the newest one. In answers, a client has to skip what it doesn't know, because those grow.
- **The history says that a key did it.** People and keys choose their own names, and they could be the same.
