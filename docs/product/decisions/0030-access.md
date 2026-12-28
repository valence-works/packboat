# 0030 · Access through the API

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the seventh step of. [How to use it](../../access.md).

## Roles

- **A member keeps the result of their roles.** `Membership.Permissions` holds what all of them allow together. A check then needs one row, also inside the query that makes a change. `Rights` works it out again in the same transaction whenever a role, a group or a member changes, and once when a new version starts.
- **Every change of access waits for the one before it**, with `Rights.LockAsync`. Otherwise somebody could accept an invitation while its role changes, and get what the role allowed before.
- **The two switches of before became roles.** `builder` and `publisher` exist because some members had only one of the two. Nobody gained or lost a right.
- **A key copies a role instead of following it.** What a pipeline may do then never changes without anybody noticing, and a key stays what its list shows. The price is a new key when a role changes.
- **A role with a limit is for keys only.** The portal's pages can't show a part of an organization yet. Until they can, such a role would promise people something that it doesn't do.
- **One place decides who may give what**, [`AccessControl`](../../../src/Portal/AccessControl.cs), for the portal and for the API.

- **An invitation is a choice of its own.** It ends when somebody gives that member less or removes them, and not when a role or a group allows less. Otherwise nobody could invite people for another provider first, and then take the roles from the groups of this one.
- **Everybody who manages access can stop any key**, also one that may do more. That is the exception to not taking away more than you have, because a leaked key has to stop fast.

## Groups

- **Packboat reads groups when somebody signs in, and never asks the provider in between.** That works with every OpenID Connect provider and needs no extra rights there. A change at the provider therefore counts from the next sign-in.
- **Only groups that give a role are stored.** The others are nobody's business here.
- **A group isn't tied to the provider that it came from.** Whoever changes the provider controls the server, and therefore Packboat. So the page about [another provider](../../sign-in.md#settings) says to look at the groups, instead of Packboat throwing them away.
- **Permissions in a token never count**, because another system would then decide what Packboat allows.

## Organizations

- **A new organization comes with a key, unless the sender names an owner to invite.** The key works without a website, and with it the sender does everything else.
- **That key or first owner may do more than the sender.** Whoever may make organizations decides who owns them, so this is the one exception to handing out no more than you have. It only counts inside that organization.

## Updating

The version before can't read the new tables. Stop the portal and the worker before the new ones start, as `packboat update` does. Going back to the version before gives a member with roles that it doesn't know fewer rights, and ends the invitations that it can't express. It also takes away what came from a group, because that version couldn't end it any more. Everybody could always read there, so everybody can again.

## The history

**A person can't look like a key.** The history writes `pipeline (key)` for a key. Packboat ignores a name from the provider that ends like that. A separate column for the kind of sender would say the same with a migration of every history.
