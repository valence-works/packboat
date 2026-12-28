# Signing in

People sign in to Packboat's website with a provider of your choice. Any provider that supports OpenID Connect works, such as Keycloak, Microsoft Entra, Auth0 or Duende IdentityServer. Programs don't sign in; they use [the API](public-api.md) with a key.

`packboat install` on [one server](one-server.md) still sets up its own Keycloak. Choosing another provider there comes next.

## Settings

Register Packboat as a web application with a secret at your provider. Allow the address `/signin-oidc` of your Packboat for signing in and `/signout-callback-oidc` for signing out. Then give the portal these settings, for example as environment variables with `__` instead of `:`.

| Setting | |
| --- | --- |
| `Identity:Authority` | The address of the provider |
| `Identity:ClientId` | The ID of the application there |
| `Identity:ClientSecret` | Its secret |
| `Identity:VerifiedEmailClaim` | The claim that says the email address was checked. The default is `email_verified` |
| `Identity:ReadUserInfo` | `true` when the provider leaves the email address out of the ID token |
| `Identity:OperatorSubjects:0` | Your ID (`sub`) at the provider. An operator creates organizations and invites their first owner |

Packboat recognizes people by the provider together with their ID there, never by their email address. Someone who moves to another provider therefore needs a new invitation.

An invitation also needs the email address it was sent to, and a provider that says it checked that address. The secret link alone isn't enough.

### Microsoft Entra

Not tried with a real Entra yet, only with a simulated provider.

- `Identity:Authority` is `https://login.microsoftonline.com/{tenant ID}/v2.0`. Use your own tenant, not `common`.
- Add the optional claims `email` and `xms_edov` to the ID token, and set `Identity:VerifiedEmailClaim` to `xms_edov`. Entra has no `email_verified`. [Optional claims](https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference)
- Entra gives people another ID in every application. A new registration makes everyone a stranger, so keep the first one.

## Accounts in Keycloak

People need an account at your provider before they can accept an invitation. In Keycloak, Packboat can make it for them, and Keycloak then mails them to choose a password. Turn on `CShells:Shells:api:Features:Keycloak` and follow [the setup](../deploy/azure/README.md#deliver-organization-invitations).

## Without the website

Set `Portal:Website` to `false` when you only use the API. Packboat then has no pages, nobody can sign in, and it needs none of the settings above.
