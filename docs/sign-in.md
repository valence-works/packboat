# Signing in

People sign in to Packboat's website with a provider of your choice. Any provider that supports OpenID Connect works, such as Keycloak, Microsoft Entra, Auth0 or Duende IdentityServer. Programs don't sign in; they use [the API](public-api.md) with a key.

On [one server](one-server.md#who-signs-people-in), `packboat install` asks for this. The rest of this page is for a Packboat that you configure yourself, and explains what a provider needs.

## Settings

Register Packboat as a web application with a secret at your provider. Allow the address `/signin-oidc` of your Packboat for signing in and `/signout-callback-oidc` for signing out. Then give the portal these settings, for example as environment variables with `__` instead of `:`.

| Setting | |
| --- | --- |
| `Identity:Authority` | The address of the provider |
| `Identity:ClientId` | The ID of the application there. The default is `nuplane-portal` |
| `Identity:ClientSecret` | Its secret |
| `Identity:VerifiedEmailClaim` | The claim that says the email address was checked. The default is `email_verified` |
| `Identity:ReadUserInfo` | `true` when the provider leaves the email address or the groups out of the ID token |
| `Identity:OperatorSubjects:0` | Your ID (`sub`) at the provider. An operator creates organizations and invites their first owner, like somebody with the role `administrator`. To find your ID, sign in once, open `/api/session` and copy `subject` |

Packboat recognizes people by the provider together with their ID there, never by their email address.

**Changing to another provider** signs everyone out and makes them strangers. Another registration at the same provider, with another client ID, also signs everyone out. A new secret doesn't. While the old one still works, an owner invites everyone again, themselves too, so that everyone has a link. After the change everyone opens their own link, within seven days. In the portal, a link for a developer always lets them build and publish images. For somebody with less, or who is only in because of a group, [invite them through the API](access.md#members-and-invitations) with the roles that they need, and `"evenIfMember": true`. Such a link only works after the change, so nobody can use it too early. Some providers, such as Keycloak, still call everybody the same after a change of only the client ID. Then people keep their membership, and just sign in again without the link. Whoever still needs a link after the change gets one when you first remove their old membership. Also replace what belongs to the provider of before, because it can mean somebody else at another one: the IDs in `Identity:OperatorSubjects`, and [the groups](access.md#groups-at-your-provider) that give roles. When nobody can get into the organization any more, [let an owner in from the server](#let-an-owner-in-from-the-server).

An invitation also needs the email address it was sent to, and a provider that says it checked that address. The secret link alone isn't enough.

Signing out ends the session in Packboat, and also at a provider that has an address for that. With another one, whoever clicks **Sign in** next can get in again without a password. Remember that on a shared computer.

### Microsoft Entra

Not tried with a real Entra yet, only with a simulated provider.

- `Identity:Authority` is `https://login.microsoftonline.com/{tenant ID}/v2.0`. Use your own tenant, not `common`.
- Add the optional claims `email` and `xms_edov` to the ID token, and set `Identity:VerifiedEmailClaim` to `xms_edov`. When the page for optional claims doesn't offer `xms_edov`, add it in the manifest of the application. [Optional claims](https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference)
- Entra has no claim that says that a mailbox was checked. `xms_edov` says that the owner of the email domain was verified. In your own tenant your administrators decide who has which address, and an invitation also needs its secret link. Don't use this with a tenant that you don't trust.
- For `Identity:OperatorSubjects`, don't use the object ID that Entra shows. It is another number.
- Entra gives people another ID in every application. A new registration makes everyone a stranger, so keep the first one.

## Groups

Packboat can give [roles to a group](access.md#groups-at-your-provider) at your provider. The provider then has to send the groups of somebody who signs in.

| Setting | |
| --- | --- |
| `Identity:GroupsClaim` | The claim with the groups, in the ID token, or in the user info with `Identity:ReadUserInfo`. The default is `groups` |
| `Identity:GroupsScope` | A scope to ask for, when the provider only sends groups then |

On one server with a provider of your own, set them with `--groups-claim`, `--groups-scope` and `--read-user-info true` of `sudo packboat provider`.

- **Entra** sends the ID of each group, not its name. Under **Token configuration**, add a groups claim to the ID token. For somebody with more than 200 groups, Entra leaves all of them out, and Packboat then sees none. If that can happen, choose **Groups assigned to the application**. That needs a P1 license, and only counts direct members. [Groups in Entra](https://learn.microsoft.com/en-us/security/zero-trust/develop/configure-tokens-group-claims-app-roles)
- **Keycloak** needs a mapper of the type **Group Membership** on the client. By default it sends the whole path, such as `/developers`.

## Invitations by email

Without these settings, whoever invites someone copies the link and sends it.

| Setting | |
| --- | --- |
| `InvitationEmail:PortalOrigin` | The address of your Packboat, such as `https://packboat.example.com` |
| `InvitationEmail:Sender` | The address that the mail comes from |
| `InvitationEmail:SmtpHost` and `InvitationEmail:SmtpPort` | The mail server, which has to support STARTTLS. The default port is 587 |
| `InvitationEmail:SmtpUsername` and `InvitationEmail:SmtpPassword` | The login for it |

## Accounts in Keycloak

People need an account at your provider before they can accept an invitation. In Keycloak, Packboat can make it for them, and Keycloak then mails them to choose a password. Turn on `CShells:Shells:api:Features:Keycloak` and follow [the setup](../deploy/azure/README.md#deliver-organization-invitations). Without the Azure template, give the portal the secret as `InvitationEmail:KeycloakClientSecret`.

## Without the website

Set `Portal:Website` to `false` when you only use the API. Packboat then has no pages, nobody can sign in, and it needs none of the settings above.

An empty Packboat first needs an organization and a key. Start it once, so that it makes its database. Then its own program makes both. In the folder of the portal, with the same settings as the running one:

```sh
echo '{"organization":"Acme"}' | dotnet Nuplane.Portal.dll --installation create-organization
echo '{"name":"first-key"}' | dotnet Nuplane.Portal.dll --installation create-key
```

The second one shows the key once. It may do everything, so use it to make [keys that can do less](public-api.md#get-a-key). For a key that can do less from the start, add for example `"permissions":["applications:read"]`.

## Let an owner in from the server

When you turn the website on later, or when no owner can sign in any more:

```sh
echo '"ann@example.com"' | dotnet Nuplane.Portal.dll --installation invite-owner
```

It shows a secret. Within seven days, open `https://packboat.example.com/#invite=` followed by that secret, and sign in with this email address. With more than one organization, add its short name after `invite-owner`.
