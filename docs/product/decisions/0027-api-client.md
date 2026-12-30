# 0027 · Builds for programs and the .NET client

26 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the fourth step of. [How to use it](../../public-api.md).

## Builds

- **One request plans, builds and publishes.** In the portal those are three steps with a person in between. A program has nobody to ask, and an image that isn't published is of no use to it.
- **A build starts from the newest published image**, not from the newest plan. Somebody who tries another version in the portal doesn't change what a pipeline builds.
- **Other packages that change don't stop a build.** The answer lists them, and the program decides. An automatic build in the portal still stops for a person, because there nobody asked for it.
- **The portal carries a build from step to step, from the database.** So it goes on after a restart, and a key that is revoked halfway doesn't leave half a build. The worker hands a step to the runner again when that failed at first or when the runner lost it.
- **After two hours a build is given up, and its step too.** Nobody watches a pipeline, and one build that waits forever would block all later ones.
- **One build at a time per project, by an index in the database.** Two pipelines at once would otherwise both start from the same image, and the last one would undo the first.
- **A build also stops before it publishes when somebody published another image in the portal in the meantime, or changed the settings of the project.** It would undo their work without a word.
- **The API is outside the CShells shell of the portal.** The shell has its own copy of every service, and work that was queued there never started.

## The client

- **It is written by hand and small.** A generated one follows the addresses instead of what you want to do, and it doesn't wait, retry or give results.
- **Every call gives a `Result`**, as the owner prefers it over exceptions. The choices for a caller are `Match`, `Then` and `OrThrow`. C# can't warn about a result that nobody looks at, so all examples end in `Match` or `OrThrow`.
- **Broken plumbing is an exception:** no connection, a key that isn't accepted, an error inside Packboat, or a request that the client should never have sent. A program can't do anything useful with those in every call.
- **A missing permission is a result.** The key works, and the program can say what it lacks.
- **Only waiting survives a restart of Packboat.** Sending a change again could do it twice, so the client doesn't.
- **It is for .NET 10 and 11.** In an app on .NET 11, C# 15 also checks in a `switch` that you handled both outcomes. [Only the release builds the part for .NET 11](0031-stable-api.md).
- **The compiler prepares the JSON.** A C# file without a project has reflection for JSON turned off, and the client failed there at first.
- **It gets the version of the Packboat release**, so nobody has to look up which ones fit together. nuget.org trusts the release workflow, so there is no key to keep.

## Tried

`tests/slice.mjs` runs the [example](../../../samples/github-pipeline/deploy.cs) unchanged, with the client as a package, against the real portal, worker and runner: it uploads a package, builds and publishes an image, and saves a version with it. That Packboat has no Azure, so there the deployment is only tested with a simulated one. On 29 December 2026 the example also [deployed to a real Azure](../checkpoint.md#the-public-api--step-8-of-8), with the client from nuget.org.
