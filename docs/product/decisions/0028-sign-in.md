# 0028 · Any provider for signing in, or none

28 December 2026. Owner approved the [design of the public API](https://claude.ai/artifact/Myr3uKjdi9tRaA54wDgQ9Q), which this is the fifth step of. [How to use it](../../sign-in.md).

## Decision

- **OpenID Connect is the module.** Entra, Auth0, Keycloak and IdentityServer all speak it, and .NET has it built in. A provider only needs settings, not code.
- **What only one provider can do is a CShells feature.** Making accounts for invited people is the first, in [`Keycloak`](../../../src/Portal/Identity/Keycloak.cs). Without it, Packboat sends the invitation itself.
- **Signing in belongs to the server, not to a CShells feature.** The design wanted a feature. But the session guards the whole site, a provider sends people back to `/signin-oidc`, and both are outside the shell at `/api`. In CShells 0.0.36 a shell's own sign-in only counts for requests that are already inside that shell. This follows from reading its code; it wasn't tried.
- **One setting switches the website off**, and signing in with it. Pages without anyone who can sign in are of no use, and neither is a provider without pages.
- **A website without a provider doesn't start.** It would otherwise look installed, and nobody could get in.
- **The provider decides whether an email address is verified, and you choose the claim.** Entra has no such claim. The closest is `xms_edov`, which says that the owner of the email domain was verified. With your own tenant, where your administrators decide who has which address, that is enough together with the secret link. Packboat turns that into the standard claim when someone signs in, so the rest of the code knows one.
- **Permissions never come from the provider.** Packboat reads them from its own database on every request.

## On one server

- **Three choices: the included Keycloak, a provider of your own, or nobody.** Keycloak stays the normal one, because it needs nothing from outside.
- **One Compose file.** Keycloak and its database are in a profile, so Docker Compose leaves them out. Every command reads the choice from `.env`. An installation from before has none, and keeps its Keycloak.
- **The first owner at another provider gets an invitation link**, because their ID there isn't known before they sign in.
- **The server can always invite an owner.** Whoever controls the server controls Packboat anyway, and a mistake at the provider must not lock everybody out.
- **The choice can't be changed after the installation yet.** Everybody would become a stranger, and that needs steps of its own.

## Consequences

An installation that lets Packboat make accounts in Keycloak has to turn the feature on. `portal-host.bicep` does that when it gets the secret for it. A portal that sends invitations, with that secret and without the feature, doesn't start, because people would get an invitation without an account.

Who changes to another provider signs everybody out. Members of before are strangers there, so an owner invites everyone first, themselves included.

## Tried

Tests sign someone in with a simulated provider, from the first page to joining an organization, with each way to say that an address is verified. Another starts Packboat without the website and without a provider, and uses it with a key. `tests/one-server-headless.mjs` installs, moves and restores a Packboat without website, and installs one that sends people to Google. Nobody signs in there. On 30 December 2026 the owner signed in with [a real Entra](../checkpoint.md#the-public-api--step-8-of-8).
