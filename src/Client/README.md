# Packboat from C#

Define, build and deploy applications with [Packboat](https://github.com/valence-works/packboat). It works with .NET 10 and later. Until version 1.0, a new version can change what you call.

```csharp
using Packboat.Client;

var packboat = new PackboatClient("https://packboat.example.com", key);

var webshop = new ApplicationDefinition("Webshop")
{
    Services =
    {
        ["web"] = new("ghcr.io/acme/webshop-web:2.3.0") { Port = 8080, Health = "/health", Connections = { ["Services__Api"] = Connect.Http("api") } },
        ["api"] = new("ghcr.io/acme/webshop-api:2.3.0") { Port = 8080, Database = new("orders-db", "orders", prefix: "ORDERS_") }
    },
    Needs = { ["orders-db"] = Database.PostgreSql }
};
await packboat.Applications.SaveAsync(webshop).OrThrow();
```

Build new versions of packages into an image, use it, and deploy:

```csharp
return await packboat.Projects.BuildAsync("webshop-api", new() { ["Webshop.Api"] = "2.4.0" })
    .Then(build => packboat.Applications.UseImagesAsync("webshop", new() { ["api"] = build.Image }))
    .Then(version => packboat.Applications.DeployAsync(version, "demo"))
    .Match(
        deployment => { Console.WriteLine($"It runs at {deployment.FirstPage}"); return 0; },
        error => { Console.Error.WriteLine($"{error.Code}: {error.Message}"); return 1; });
```

Set up everything that such a build needs. You can run this again, because it only changes what is different:

```csharp
await packboat.Environments.CreateAsync(new("demo", "production", Postgres: true, Approve: true)).OrThrow();
await packboat.Registries.CreateInAzureAsync(new("images", "production", Approve: true)).OrThrow();
await packboat.Feeds.SaveAsync(new("company", "https://nuget.example.com/v3/index.json", username, password)).OrThrow();
await packboat.Projects.SaveAsync(new("webshop-api", "images", Feed: "company")).OrThrow();
```

Start with a template, which is an application file that says what to ask:

```csharp
await packboat.Templates.SaveAsync(File.ReadAllText("blog.yaml")).OrThrow();
var blog = await packboat.Templates.UseAsync("blog", new("Blog of Ada") { Answers = new() { ["web"] = new() { ["Title"] = "Ada writes" } } }).OrThrow();
```

Decide who may do what:

```csharp
await packboat.Roles.SaveAsync(new("deployer", ["applications:read", "applications:deploy"])).OrThrow();
await packboat.Groups.SetRolesAsync("developers", ["developer"]).OrThrow(); // A group at the provider that signs people in
var invited = await packboat.Invitations.CreateAsync(new("ann@example.com", ["owner"])).OrThrow(); // invited.Link
var pipeline = await packboat.Keys.CreateAsync(new("pipeline", Role: "pipeline")).OrThrow(); // pipeline.Secret
```

- **Every call gives a result.** `Then` goes on with the next call and skips the rest after a failure. `Match` makes you handle both outcomes. On .NET 11, a `switch` over `Success` and `Failure` does too.
- **`OrThrow()` is for scripts.** C# doesn't warn when you ignore a result, so end every chain with `Match` or `OrThrow`.
- **You get an exception when something is broken:** Packboat can't be reached, it doesn't accept the key, or it has an error inside.
- **Until 1.0, use the version of your Packboat.** `sudo packboat status` shows it.
- **`BuildAsync` and `DeployAsync` wait until the work is done.** `StartBuildAsync` and `StartDeployAsync` don't.

In an app with dependency injection, add it like this and ask for a `PackboatClient`:

```csharp
builder.Services.AddPackboat(options => builder.Configuration.GetSection("Packboat").Bind(options)); // Address and Key
```

Keep `AddStandardResilienceHandler` away from this client. It sends changes again after an error, which could deploy or roll back twice, and it gives up on a build that is still getting its packages. If your app adds it to every HTTP client, as the service defaults of Aspire do, take it away again:

```csharp
#pragma warning disable EXTEXP0001 // Microsoft still calls this method experimental.
builder.Services.AddPackboat(options => builder.Configuration.GetSection("Packboat").Bind(options)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
```

[How to get a key](https://github.com/valence-works/packboat/blob/main/docs/public-api.md#get-a-key)
