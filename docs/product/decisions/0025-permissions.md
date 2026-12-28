# 0025 · Permissions

26 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the first step of. Packboat has to work completely without its portal and without Keycloak, so people and programs need one way to say what they may do.

## Decision

Code asks for a permission, never for a role. A role is only a name for a set of permissions.

- **The names are in [`Permission`](../../../src/Persistence/Permissions.cs)**, next to [`BuiltInRole`](../../../src/Persistence/Roles.cs), the only place that knows what each role allows.
- **Every address of an organization states its permission** with `RequirePermission`. One filter checks it before any other code of Packboat runs, in [`Access`](../../../src/Portal/Access.cs). An address that states nothing refuses everyone.
- **The permission closest to the address counts**, so an address can ask for something else than its group.
- **Someone from outside the organization gets 404**, someone without the permission gets 403.
- **Packboat reads the rights again on every request.** Taking one away works at once.
- **A change that must not race with a change of rights** checks again inside its own transaction or query, with `Allowed`.

## What today's members may do

| | Permissions |
| --- | --- |
| Every member | `applications:read` `projects:read` `infrastructure:read` |
| May build images and change applications | `applications:edit` `applications:deploy` `settings:edit` `images:build` |
| May publish images | `images:publish` |
| Maintains a project | `projects:maintain`, only in that project |
| Owner | All of the above, `projects:manage` `infrastructure:manage` `access:manage` |
| Operator, from the configuration | `installation:manage` |

Nobody gained or lost a right. Some addresses used to say that something doesn't exist, or that the request is wrong, before they looked at the sender. They now say 403 first.

`projects:read` and `projects:maintain` are not in the approved design. Without the first, a key couldn't read builds without also reading applications. The second is what maintainers of a project already had.

## Evidence

A test calls every address as each kind of member and compares the result with [the recorded list](../../../tests/Packboat.Tests/Permissions/endpoint-access.txt). A new address, or another permission on one, therefore shows up in a review. It also checks that an outsider gets 404, that a change without a verification token is refused, and that no answer may be cached.

The list doesn't show what an address does only for some, inside its own code with `Can`. One example is the deployment in a publication's blueprint, which takes `infrastructure:manage`. The browser journeys cover those.

Before the merge, an independent review ran `main` and this change side by side: 4662 answers each, with and without a token and a local runner. Every difference was a 403 that used to be a 400, 404 or 409.

## Later steps

Keys use the same permissions, limited to projects and environments. The switches of before became roles, and an organization can define its own: [decision 0030](0030-access.md). The portal still looks at the role and the two switches; it moves to permissions with the rest of the portal.
