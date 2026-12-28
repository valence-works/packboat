# 0031 · A stable API and client

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is part of the seventh step of. [How to use it](../../public-api.md).

## The API

- **`v1` only grows.** `openapi-released.json` in the tests is the description that the last release had. A test fails when something in it disappears or gets another type, when a request needs more than it did, or when an answer leaves out what it always had.
- **New addresses, fields and words can always come.** So a program has to accept a word that it doesn't know, and the descriptions say that too.
- **A release needs the newest description in that file.** Its workflow stops when somebody forgot. From 1.0, it also compares with the file of the release before, so a pull request can't take something away by changing both files.
- **Until 1.0 that file may also lose something.** That shows up in the pull request, and the release notes have to name it. After 1.0, a change that breaks programs needs a `v2`.
- **The test doesn't see behaviour.** A lower limit for a field, another code for the same mistake, or another permission for the same address, still needs an eye in the review.

## The client

- **From 1.0, a release compares the client with the one before it.** `deploy/pack-client.sh` uses the package validation of .NET for that, and stops the release before anything is published. Only a new major version can take something away.
- **On .NET 11, C# 15 knows that a result has two outcomes.** The package has a second build for that, where `Result` is a `closed` type. Only the release makes it, so nobody else needs the SDK of .NET 11. Writing the attribute behind `closed` by hand in the .NET 10 build isn't possible: newer versions of the .NET 10 SDK refuse it.

## Tried

With the packed client, an app on .NET 11 got no warning for a `switch` with both outcomes, and a warning for one without the failure. An app on .NET 10 also ran with that package. On .NET 10 the compiler still asks for a `_` case, so use `Match` there. Packing a client without `OrThrow` as 1.1.0 was refused after a 1.0.0 that had it.
