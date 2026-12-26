# The API

For programs that work with Packboat, such as a pipeline. It is under `/api/v1` of your Packboat, and it is being built: [the roadmap](product/roadmap.md) says which part comes when. Until then it can change.

## Get a key

A program sends a key with every request. Make the first one on the server:

```sh
sudo packboat key create --name first-key
```

This key may do everything and works for 90 days. For one job, make a key that can do less:

```sh
sudo packboat key create --name reader --permission applications:read --permission projects:read
```

Packboat shows a key once and stores only a hash of it. If you lose it, make another one.

```sh
curl https://packboat.example.com/api/v1/me --header "Authorization: Bearer packboat_..."
```

`me` shows which organization the key belongs to, what it may do and when it expires. The [description in OpenAPI format](../tests/Packboat.Tests/Api/openapi.json) lists every address. Your own Packboat has it at `/api/v1/openapi.json`.

## What you can read

| Address | What it shows | Permission |
| --- | --- | --- |
| `/applications` | Every application: its newest version, where it is deployed, and how it runs there | `applications:read` |
| `/applications/webshop` | The same, for one application | `applications:read` |
| `/applications/webshop/versions` | Its saved versions | `applications:read` |
| `/applications/webshop/versions/3` | One version as an [application file](application-file.md) | `applications:edit` |
| `/environments` | The environments in Azure | `infrastructure:read` |
| `/projects` | The projects, with the newest published image of each | `projects:read` |

**Applications, projects and environments have a short name**, such as `webshop`. Packboat makes it from the title, the first time that a program asks. It is unique in the organization, and stays the same when somebody changes the title. A second "Webshop" becomes `webshop-2`.

## Limit a key

A pipeline that deploys to Demo has no business in Production:

```sh
sudo packboat key create --name pipeline --permission applications:deploy --environment demo --project webshop-api
```

- **Everything else doesn't exist for this key.** Lists leave it out, and asking for it by name gives `404`.
- **A key without a limit also reaches what is made later.** A limited one doesn't.
- **An application has no limit of its own.** This key can deploy every application of the organization, but only to Demo.
- **`access:manage`, `installation:manage` and `infrastructure:manage` don't go together with a limit**, because they are about the whole organization.

## Rules for keys

- **A key belongs to one organization**, and can't reach another one. It keeps working when the person who made it leaves.
- **A key can only give permissions that it has itself.** That takes `access:manage`.
- **A key works for one year**, unless you choose another date. With `access:manage` or `installation:manage` it works 90 days at most, because a thief doesn't need a second factor.
- **A program can make its own successor.** With `access:manage`, it makes a new key and then revokes the old one.
- **Revoking works at once**, with `sudo packboat key revoke <name>` or through the API. The keys that it made keep working. The list shows who made which. A key with `access:manage` can revoke every key of its organization, also one that may do more.
- **A backup has the keys of that moment.** After a restore, keys that you revoked later work again. `packboat restore` lists them.

[Decision 0025](product/decisions/0025-permissions.md) has all permissions.

## When a request is refused

The answer has the form of [problem details](https://www.rfc-editor.org/rfc/rfc9457). Let your program look at `code`, which stays the same. The text in `detail` is for people.

```json
{ "title": "Forbidden", "status": 403, "detail": "The key doesn't have access:manage.", "code": "missing-permission" }
```
