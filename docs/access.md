# Who may do what

Packboat decides with permissions, such as `applications:deploy`. A role is a name for a set of them. People get roles from an invitation, from an owner, or from their group at the provider that signs them in. Programs have [a key](public-api.md#get-a-key), which can also get what a role allows.

Everything on this page is under `/api/v1` and takes `access:manage`, unless it says something else. From C#, it is in `Members`, `Invitations`, `Roles`, `Groups` and `Installation` of [the client](public-api.md#from-c). In the portal, it is under **Settings → People and access** for everybody with `access:manage`. There they invite and remove people and choose their roles. Roles, groups and keys go through the API.

## Roles

| Role | What it allows |
| --- | --- |
| `reader` | See applications, projects and infrastructure |
| `builder` | Also change and deploy applications, fill in values, and build images |
| `publisher` | What a reader sees, and publish images |
| `developer` | What a builder and a publisher do together |
| `pipeline` | For a key: change and deploy applications, and build and publish images |
| `owner` | Everything in the organization |
| `administrator` | What an owner does, and make organizations |

These always exist and can't change. `GET /roles` shows the permissions of each. Add your own with `POST /roles`:

```sh
curl https://packboat.example.com/api/v1/roles --header "Authorization: Bearer $KEY" --json '{
  "name": "deployer", "permissions": ["applications:read", "applications:deploy"]
}'
```

- **To change a role, send it again.** That counts at once for every member who has it.
- **A key keeps what it got.** It copies the role when somebody makes it, with `"role": "deployer"` instead of `permissions`, or with `sudo packboat key create --role deployer`. For another role, make another key.
- **With `projects` or `environments`, a role reaches only those.** Such a role works for keys. People can't have one yet, because the pages of the portal can't show a part of an organization.
- **`DELETE /roles/deployer` removes a role** that no member, invitation or group has.

[Decision 0025](product/decisions/0025-permissions.md) explains every permission.

## Members and invitations

| Address | What it does |
| --- | --- |
| `GET /members` | Shows who is in, with their roles, groups and permissions |
| `PUT /members/{id}` | Gives a member these `roles` instead of the ones they have |
| `DELETE /members/{id}` | Takes away all access at once |
| `GET /invitations` | Shows the invitations that are still open. With `evenIfMember`, the link only works after a change of provider |
| `POST /invitations` | Invites somebody: `email` and `roles`. For a member, see [another provider](sign-in.md#settings) |
| `DELETE /invitations/{id}` | Makes the link stop working |

The answer to an invitation has the `link`, once. Packboat also mails it when [email is set up](sign-in.md#invitations-by-email), and `sentAt` says whether that worked. The link works once, within seven days, for somebody who signs in with that email address. When you invite the same address again, the earlier link stops working. So does a link for a member when somebody gives them roles that allow less, or removes them. A change of what a role or a group allows ends no links, because somebody chose the roles of an invitation separately. Look at `GET /invitations` then, and revoke what should end too. Links from the server also end when somebody, or a group, stops being an owner. Somebody who is in because of a group can also accept one, and then has the roles of both.

A member who came in through a group has an email address here only when the provider says that it checked it.

- **Nobody hands out more than they have.** That goes for people and keys, for members, invitations, groups and roles. Changing or removing somebody who may do more is refused too. Only a key can be stopped by everybody with `access:manage`, because a leaked one has to stop fast.
- **An organization with an owner keeps one.** Packboat refuses to remove the last member with the role `owner` or `administrator`, or to take that role away. An owner because of a group doesn't count, because the provider can end that.
- **Removing somebody doesn't stop the keys that they made.** `GET /keys` shows who made which, and [any of them can be revoked](public-api.md#rules-for-keys).

## Groups at your provider

With Entra, Auth0, Keycloak and others you can decide there who gets in. Say once what a group gives:

```sh
curl https://packboat.example.com/api/v1/groups --header "Authorization: Bearer $KEY" --json '{
  "name": "6f1c0a52-...", "roles": ["developer"]
}'
```

Everybody in that group then becomes a member by signing in, without an invitation. The name is what your provider sends. [How to make it send groups](sign-in.md#groups).

- **A change at the provider counts from the next sign-in.** To shut somebody out now, remove them here too. While they are in the group, they get in again by signing in.
- **A group belongs to the provider of now.** When you change to another provider, first take the roles from the groups. Otherwise a group with the same name there gives the same roles.
- **What a group gives changes at once** for its members in Packboat. Send the group again for that. With an empty list of roles it gives nothing any more, and whoever has no other role is out.
- **Roles add up**, from groups and from Packboat.

## More organizations

A Packboat can hold more than one organization. They share the server and the provider, and see nothing of each other. These addresses take `installation:manage`, which `administrator` has and `owner` doesn't.

| Address | What it does |
| --- | --- |
| `GET /organizations` | Shows all of them |
| `POST /organizations` | Makes one: `name`, `title`, and to invite somebody `owner` with an email address. `sampleProject` puts an example in it. |
| `POST /organizations/{name}/first-owner` | Invites another first owner with `email`, as long as nobody accepted the first invitation |
| `GET /installation` | Shows the version of Packboat, whether it has a website, and what is wrong with its backup |

Without an `owner`, the answer to a new organization has the first key for it, which owns the organization for 90 days. A key works in one organization, so go on with that one: invite people, or make a key for a pipeline. Then revoke it. When you lose that answer, make another key with `sudo packboat key create --organization acme` on [one server](one-server.md). On another Packboat, run `echo '{"name":"second-key"}' | dotnet Nuplane.Portal.dll --installation create-key acme` in the folder of the portal, with [its settings](sign-in.md#without-the-website). Then revoke `first-key`.

On [one server](one-server.md), add `--organization acme` to `sudo packboat key`, `user invite` and `azure connect` when there is more than one.
