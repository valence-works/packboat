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
- **C# 15 knows that a result has two outcomes.** Its compiler looks for the attribute `IsClosedType`, which it puts on a `closed` class itself. The client has that attribute by hand, because its .NET 10 build can't use the keyword. A second build for .NET 11 would give the same, and every machine that builds Packboat would need another SDK.

## Tried

An app with the .NET 11.0.101 SDK got no warning for a `switch` with both outcomes, and a warning for one without the failure. Without the attribute it warned about both. On .NET 10 the compiler still asks for a `_` case, so use `Match` there. Packing a client without `OrThrow` as 1.1.0 was refused after a 1.0.0 that had it.
