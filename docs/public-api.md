# The API

For programs that work with Packboat, such as a pipeline. From C#, use [the client](#from-c). To deploy from GitHub, copy [the example](../samples/github-pipeline/README.md). To set up everything without a browser, start from [this script](../samples/headless/README.md).

The API is under `/api/v1` of your Packboat. The portal uses it too, so a program can do [what somebody does there](product/decisions/0032-portal-uses-the-api.md). Until version 1.0 it can change.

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
| `/azure-connections` | Where in Azure Packboat can work, without secrets | `infrastructure:read` |
| `/environments` | The environments in Azure | `infrastructure:read` |
| `/registries` | The registries for images | `infrastructure:read` |
| `/feeds` | The NuGet feeds that projects get packages from | `infrastructure:read` |
| `/base-images` | The images that a project can start from | `infrastructure:read` |
| `/infrastructure-changes` | The last 100 environments and registries that somebody asked for, and how far they are | `infrastructure:read` |
| `/projects` | The projects, with the newest published image of each | `projects:read` |
| `/projects/webshop-api/settings` | How it makes its images | `projects:read` |
| `/projects/webshop-api/releases` | The images that it published, and which one is stable | `projects:read` |
| `/projects/webshop-api/builds` | The last 100 builds that programs started | `projects:read` |
| `/applications/webshop/environments/demo` | What runs in Demo, how it runs, and the last change | `applications:read` |
| `/applications/webshop/environments/demo/changes` | The last 100 deployments, rollbacks and removals | `applications:read` |

**Applications, projects, environments, connections, registries and feeds have a short name**, such as `webshop`. Packboat makes it from the title, the first time that a program asks. It is unique in the organization, and stays the same when somebody changes the title. A second "Webshop" becomes `webshop-2`.

## Connect Azure

Packboat needs a login for Azure that works in one resource group. The [short script](one-server.md#connect-azure) that `sudo packboat azure connect` shows makes one. You can also make it yourself: it needs the roles Contributor and Role Based Access Control Administrator on the resource group. Send it to `/azure-connections`, which takes `infrastructure:manage`.

```sh
curl https://packboat.example.com/api/v1/azure-connections --header "Authorization: Bearer $KEY" --json '{
  "name": "production", "tenant": "...", "subscription": "...", "client": "...", "resourceGroup": "packboat", "secret": "..."
}'
```

- **Packboat tries the login first**, and saves it only when it works. Azure can need a few minutes for a new login. Until then the answer is `azure-not-ready`.
- **It works at once**, without a restart. Packboat encrypts the secret in its database, and the API never shows it.
- **For a new secret, send the same request again** with that secret. The login itself can't be replaced by another one, because what it made belongs to it.
- **A connection from `packboat azure connect` is in the list too**, with `fromServer`. It only changes on the server.
- **`DELETE /azure-connections/production` forgets a connection** that Packboat made nothing with. After a failure, [give up](#create-an-environment-or-a-registry-in-azure) first. The login stays in Azure.
- **`packboat status` doesn't check these connections**, and after a restore Packboat doesn't look in their resource groups for things that are newer than the backup.

## Create an environment or a registry in Azure

```sh
curl https://packboat.example.com/api/v1/environments --header "Authorization: Bearer $KEY" --json '{
  "name": "demo", "connection": "production", "postgres": true
}'
```

A registry goes to `/azure-registries`, with a `name` and a `connection`. Both take `infrastructure:manage`.

**First you see what Azure will create.** The answer is `202` with the change, and `Location` has its address. When its `status` is `waiting`, `creates` lists every resource that is still missing, and Azure does nothing yet. Say yes with `POST /infrastructure-changes/{id}/approve`, or no with `/discard`. A plan only creates things. Packboat refuses one that would change or delete something.

- **A script can say yes in advance** with `"approve": true`. An environment then takes about ten minutes.
- **Azure sends a bill for what it creates**, also for an environment without applications.
- **Sending the same request again is safe.** It shows what is going on or ready, and goes on where it failed. For the same `name`, the connection and `azureName` stay as they were, until you give up. A yes in advance is refused with `other-plan` when somebody else already asked for the same environment with a PostgreSQL server.
- **For a PostgreSQL server later, send the request again** with `"postgres": true`.
- **If `status` is `failed`, `error` says why.** What Azure already created stays there. With `/discard` you give up. The name is then free again, unless the environment was ready before and only its PostgreSQL server failed. That environment stays as it was.
- **Packboat doesn't take a PostgreSQL server away** that Azure already started on. For an environment without one, send another title, and also another name if the first environment stays.
- **Packboat can't delete an environment or a registry yet.** Delete it in Azure.

## Set up a project

A project turns packages into images. It needs a registry for them, and usually a feed that has your packages.

| Address | What it does | Permission |
| --- | --- | --- |
| `POST /registries` | Adds a registry in Azure that already exists: `name`, `address`, `username`, `password` | `infrastructure:manage` |
| `POST /feeds` | Adds a NuGet feed: `name`, `address`, and for a private one `username` and `password` | `infrastructure:manage` |
| `POST /base-images` | Adds an image that projects can start from: `image`, `title` | `infrastructure:manage` |
| `POST /projects` | Makes a project, or changes what you send | `projects:manage` |
| `PUT /projects/webshop-api/automatic-builds` | Builds an image when the feed has a new version: `package`, `versions`, `prereleases`. `DELETE` stops that. | `projects:maintain` |
| `PUT /projects/webshop-api/maintainers/{id}` | Lets a member maintain this project. `DELETE` takes that away, and `GET` without an ID shows who does. | `projects:manage` and `projects:maintain` |

```sh
curl https://packboat.example.com/api/v1/projects --header "Authorization: Bearer $KEY" --json '{
  "name": "webshop-api", "registry": "images", "feed": "company"
}'
```

- **Packboat tries a registry or feed before it saves it.** It encrypts the password, and the API never shows it. For a new password, send the same request again. Without a username and password, a feed keeps the ones that it has. The address can't change, because projects use it.
- **What you leave out of a project stays as it is.** A new project gets the path `repository` from its name, after the prefix of this Packboat in a registry that Packboat created, and as `baseImage` the CShells host. An empty `feed` takes the feed away. A new project can leave `registry` and `baseImage` open with an empty text, and can't publish or build until it has them.
- **Without a `name`, you make a new one**, and its short name comes from the `title`. A script should send the name, because then it can run again.
- **Every project in your organization has a `repository` of its own**, so that no build replaces the image of another project.
- **A `baseImage` that isn't in the list of the portal yet also takes `infrastructure:manage`**, because every project can choose from that list.
- **`settings` is a JSON object with the settings of the CShells host.** Everybody who can see the project can read them, so keep secrets out. [Values for an environment](#save-an-application) are the place for those.
- **Send `basedOn` with the `revision` that you looked at**, and Packboat refuses with `changed` when somebody else saved something in the meantime.
- **When nothing changed, nothing happens.** A real change ends a build that is going on.
- **Automatic builds start from the last image that you built with the current settings.** So build one yourself first, and again after you change the settings of the project.
- **An automatic build doesn't publish its image.** Somebody does that in the portal, after a look at what changed. A program starts [a build](#build-an-image) itself, which does publish.

## Save an application

Send the complete [application file](application-file.md) to `/applications`, in YAML or in JSON. This takes `applications:edit`.

```sh
jq --null-input --rawfile file webshop.yaml '{ name: "webshop", file: $file }' |
  curl https://packboat.example.com/api/v1/applications --header "Authorization: Bearer $KEY" --json @-
```

```json
{ "name": "webshop", "title": "Webshop", "version": 3, "changed": true }
```

- **The first time makes the application, and later ones add a version.** When nothing changed, `changed` is `false` and there is no new version. So a pipeline can always send the file.
- **`name` is the short name**, and says which application this is, also when somebody changes its title. Without it, Packboat looks for the application with the title in the file. A pipeline should always send it.
- **The order in the file doesn't matter.** A tag that refers to another image now does make a new version.
- **Send `basedOn` with the version that you edited**, and Packboat refuses with `newer-version` when somebody saved another one in the meantime. Without it, yours becomes the newest.

**To change only images, send them to `/applications/webshop/images`.** The rest of the newest version stays as it is.

```json
{ "images": { "api": "ghcr.io/acme/webshop-api:2.4.0" } }
```

### Use a template

A template is an application file that [says what to ask](application-file.md#a-file-as-a-template). The list takes `applications:read`. The rest takes `applications:edit`, because a template holds settings.

| Address | What it does |
| --- | --- |
| `GET /templates` | Lists the templates of your organization and those that come with Packboat |
| `GET /templates/orchard-core` | Shows the file, its questions, its secrets and the database servers it needs |
| `GET /templates/orchard-core/images` | Checks which images you can use. A `problem` says why not. |
| `POST /templates` | Saves the `file`, or replaces it. `name` and `basedOn` work as for [an application](#save-an-application), and `basedOn: 0` never replaces one. |
| `DELETE /templates/blog` | Removes a template of your organization. Applications that were made from it stay. |
| `POST /templates/orchard-core/applications` | Makes an application |

```sh
curl https://packboat.example.com/api/v1/templates/blog/applications --header "Authorization: Bearer $KEY" --json '{
  "title": "Blog of Ada", "answers": { "web": { "Title": "Ada writes" } }
}'
```

- **This always makes a new application.** When the name is in use, Packboat refuses with `name-taken`. To change the application afterwards, [save it](#save-an-application) as usual.
- **`images` replaces images that you can’t use**, such as `{ "web": "ghcr.io/acme/blog:2.0" }`.
- **Leave secrets out.** The [check of a deployment](#deploy-an-application) names them, with what the template says about each.

What an environment fills in itself, such as values and copies, is at `/applications/webshop/environments/demo/settings`. Read it with `GET` and replace it with `PUT`. Both take `settings:edit`. It takes effect with the next deployment.

## Build an image

These are under `/projects/webshop-api`. [Set up the project](#set-up-a-project) first. To follow a build, a key also needs `projects:read`.

| Address | What it does | Permission |
| --- | --- | --- |
| `POST /packages` | Adds a package. The body is the `.nupkg` file, as `application/octet-stream`. | `images:build` |
| `POST /builds` | Builds an image and publishes it | `images:build` and `images:publish` |
| `GET /builds/{id}` | Shows how far it is, and in the end the image with its digest | `projects:read` |
| `GET /builds/{id}/log` | Its log, as text | `projects:read` |

```sh
curl https://packboat.example.com/api/v1/projects/webshop-api/builds \
  --header "Authorization: Bearer $KEY" --json '{ "packages": { "Webshop.Api": "2.4.0" } }'
```

- **Name only what changes.** The other packages stay as they are in the newest published image. Without `packages`, you build the same ones again on the newest base image.
- **Packboat gets a version that it doesn't have from the feed of the project**, or else from the one that the previous version came from. When a feed stops working, give every package that came from it a newer version, from the new feed or by uploading it. You only upload a package that isn't there.
- **A version never changes.** Another file with the same version is refused with `package-differs`.
- **`otherChanges` lists what changed along**, because your packages need it. The build doesn't stop for that. Look at it before you deploy if you want to decide yourself.
- **One build at a time per project.** Another one is refused with `busy`. A build also stops before it publishes when somebody changes the settings of the project, or publishes another image in the portal, in the meantime.
- **It goes on when Packboat restarts.** Only a step that the build program was working on at that moment fails, and then you start again. After two hours, a build that is still not done ends.
- **The image is published only after the test start** that every build gets.

**One image of a project can have the tag `stable`.** Give it to another one with `POST /stable` and its `digest`, which takes `projects:maintain`. The answer is `202`, and `Location` shows when the registry has it. With `basedOn`, the digest that was stable when you looked, Packboat refuses when somebody else moved the tag in the meantime. With `repository`, it refuses when the project publishes to another place by now. Going back is the same request with an older image.

## Deploy an application

These four are under `/applications/webshop/environments/demo` and take `applications:deploy`. To follow what you started, a key also needs `applications:read`. Send them with `POST`. Every field is optional.

| Address | What it does | Fields |
| --- | --- | --- |
| `/check` | Shows what a deployment would do, and changes nothing | The same as `/deploy` |
| `/deploy` | Brings a version to the environment | `version`, `publicService`, `private`, `secrets`, `replace`, `basedOn` |
| `/rollback` | Goes back to the deployment before, with the version, values and secrets that it had | `from`, `replace` |
| `/remove` | Takes the application away. Its versions, secrets and files stay. The e-mail for when it is down is off after that, and somebody turns it on again in the portal. | `from`, `replace` |

```sh
curl https://packboat.example.com/api/v1/applications/webshop/environments/demo/deploy \
  --header "Authorization: Bearer $KEY" --json '{ "version": 3, "secrets": { "api": { "ApiKey": "..." } } }'
```

**A change takes minutes, so the answer comes before it is done.** It is `202` with the change, and `Location` has its address. Ask that address every few seconds until `status` is no longer `running`. If it is `failed`, `error` says why. After a failed deployment or rollback, Packboat brings back the old version. If Azure refuses that too, `error` says so, and you deploy again. A failed removal can have taken away a part, and you can send it again.

- **Without `version`, you deploy the newest.**
- **A secret goes to the Key Vault of the environment and never comes out.** Send it the first time, or when it changes. `/check` shows which ones still need a value.
- **`/check` names every setting.** It shows the value to a key with `applications:edit`, or with `settings:edit` when the environment fills it in.
- **To deploy exactly what a check showed, send its `plan` as `basedOn`**, with the same fields. Packboat refuses with `changed` when anything is different by now.
- **The public address stays where it is.** The first time, Packboat gives it to the only HTTP service that no other service calls. If there are more, the application gets none until you send `publicService`. The deployment shows it as `address`, and `firstPage` is the same address with the [`path`](application-file.md) of that service. For an application that Packboat 0.2.0 deployed, `firstPage` ends in `/` until you deploy it again.
- **Send `from` with a rollback, and sending it twice is safe.** It is the `id` of the change that you want to undo, such as the deployment that your pipeline just did. Without it, a second rollback goes forward again. A removal takes `from` too, with the change that brought what runs now.
- **Every deployment counts for a rollback, also one of the same version.** Deploying version 2 twice and then rolling back leaves you on version 2.
- **One change at a time.** Until it is done, others are refused with `busy`.
- **Packboat doesn't overwrite what somebody changed in Azure.** The change then fails, and `changedOutside` names the services. Send `replace` to overwrite them.
- **The history shows the name of the key** with `(key)` after it.

## From C#

```sh
dotnet add package ValenceWorks.Packboat.Client
```

It works with .NET 10 and later, also in a trimmed app and in a [C# file without a project](../samples/github-pipeline/deploy.cs). [What it looks like](../src/Client/README.md).

- **Every call gives a result**, with either the value or an `Error` with a `code` as below. The client has a few of its own: `build-failed`, `deployment-failed`, `rollback-failed`, `removal-failed`, `creation-failed`, `change-failed`, `discarded`, `changed-outside` and, for a package that isn't on your disk, `no-file`. `Then` goes on after a success, `Match` handles both, and `OrThrow` is for a script that has to stop. In an app on .NET 11, a `switch` over `Success` and `Failure` works too, and the compiler warns when you forget one.
- **An exception means that something is broken:** Packboat can't be reached, it doesn't accept the key, or it has an error inside.
- **`BuildAsync`, `DeployAsync`, `RollBackAsync` and `RemoveAsync` wait until the work is done.** So do `CreateAsync` for an environment and `CreateInAzureAsync` for a registry, or until their plan waits for a yes. They wait up to five minutes for a Packboat that restarts in between. The ones that begin with `Start` don't wait.
- **It has the version number of Packboat.** Until 1.0, a new one can change what you call, so use the version that you installed. From 1.0, [nothing disappears](product/decisions/0031-stable-api.md) from the client or from `/api/v1`, so an older client works with a newer Packboat.
- **It never sends a change twice.** If your app does that for every request, turn it off for this client.

## Limit a key

A pipeline that deploys to Demo has no business in Production:

```sh
sudo packboat key create --name pipeline --permission applications:deploy --permission applications:read --environment demo --project webshop-api
```

- **Everything else doesn't exist for this key.** Lists leave it out, and asking for it by name gives `404`. The key also sees only the Azure connections of its environments, and only the registries and feeds of its projects.
- **A key without a limit also reaches what is made later.** A limited one doesn't.
- **An application has no limit of its own.** This key can deploy every application of the organization, but only to Demo.
- **`access:manage`, `installation:manage` and `infrastructure:manage` don't go together with a limit**, because they are about the whole organization.

The role of [an organization](access.md#roles) saves you the list: `--role pipeline` instead of every `--permission`.

## Members, roles and organizations

A program can do everything that an administrator does: invite people, give roles to them or to a group at your provider, and make organizations. [Who may do what](access.md)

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
{ "title": "Forbidden", "status": 403, "detail": "You don't have access:manage.", "code": "missing-permission" }
```

**After `409` with `changed` or `newer-version`**, look again before you send it once more. **Try again later** after `429` and `503`, and after `409` with `busy`. Those say that a registry, Azure or another change is in the way, not that your request is wrong. Packboat refuses a field that it doesn't know, so a typing mistake never deploys something else.
