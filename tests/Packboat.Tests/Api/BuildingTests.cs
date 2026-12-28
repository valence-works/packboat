using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

/// <summary>The worker and its runner aren't here, so a test says itself how each step ends.</summary>
public sealed class BuildingTests(PortalHost portal) : ApiTests(portal)
{
    private const string Builds = "/api/v1/projects/webshop-api/builds";
    private static readonly string[] Pipeline = [Permission.ProjectsRead, Permission.ImagesBuild, Permission.ImagesPublish];
    private readonly Guid project = Guid.NewGuid(), feed = Guid.NewGuid();

    [Fact]
    public async Task A_build_goes_from_a_version_in_the_feed_to_a_published_image()
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "2.4.0");
        var answer = await http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "2.4.0" }), Stop);
        Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
        var started = (await answer.Content.ReadFromJsonAsync<Build>(Stop))!;
        Assert.Equal($"{Builds}/{started.Id}", answer.Headers.Location!.ToString());
        Assert.Equal((BuildStatus.Running, BuildStep.Resolve, "pipeline (key)"), (started.Status, started.Step, started.RequestedBy));
        Assert.Equal([new("webshop.api", "2.4.0")], started.Packages);

        var operation = await OperationAsync(started.Id);
        var input = PortalJson.Decode<OperationInput>(operation.InputJson);
        Assert.Equal((OperationKind.Plan, feed, "acme/webshop-api", false), (input.Kind, input.DependencyFeedId, input.Destination?.Repository, input.PublicationDeferred));
        await ResolveAsync(started.Id, ("webshop.api", "2.4.0"), ("serilog", "4.0.0"));
        Assert.Empty((await StepAsync(http, started.Id, BuildStep.Build)).OtherChanges);
        await EndAsync(started.Id, OperationKind.Build, new(Image: "sha256:local"));
        await StepAsync(http, started.Id, BuildStep.Publish);
        await PublishAsync(started.Id, "1");

        var done = await DoneAsync(http, started.Id);
        Assert.Equal((BuildStatus.Succeeded, Image("1"), null), (done.Status, done.Image, done.Error));
        Assert.NotNull(done.CompletedAt);
        // The project shows the same image.
        Assert.Equal(done.Image, Assert.Single((await http.GetFromJsonAsync<Project[]>("/api/v1/projects", Stop))!).Image);
        Assert.Equal(done.Id, Assert.Single((await http.GetFromJsonAsync<Build[]>(Builds, Stop))!).Id);
    }

    [Fact]
    public async Task The_next_build_keeps_the_other_packages_and_lists_what_changed_along()
    {
        using var http = await PipelineAsync();
        foreach (var (id, version) in new[] { ("webshop.api", "1.0.0"), ("webshop.mail", "1.0.0"), ("webshop.api", "1.1.0") }) Portal.Packages.Push(id, version);
        await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0", ["Webshop.Mail"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"), ("webshop.mail", "1.0.0"), ("serilog", "4.0.0"), ("polly", "8.0.0"));

        var second = await FinishAsync(http, new() { ["webshop.api"] = "1.1" }, "2", ("webshop.api", "1.1.0"), ("webshop.mail", "1.0.0"), ("Serilog", "4.1.0"), ("dapper", "2.0.0"));
        Assert.Equal([new("webshop.api", "1.1.0"), new("webshop.mail", "1.0.0")], second.Packages);
        Assert.Equal([new("dapper", null, "2.0.0"), new("polly", "8.0.0", null), new("serilog", "4.0.0", "4.1.0")], second.OtherChanges);

        // Without a version, the same packages are built again.
        var third = await FinishAsync(http, [], "3", ("webshop.api", "1.1.0"), ("webshop.mail", "1.0.0"), ("serilog", "4.1.0"), ("dapper", "2.0.0"));
        Assert.Equal(second.Packages, third.Packages);
        Assert.Empty(third.OtherChanges);
    }

    [Fact]
    public async Task A_failed_build_says_why_and_the_next_one_starts_from_the_published_image()
    {
        using var http = await PipelineAsync();
        foreach (var version in new[] { "1.0.0", "1.1.0" }) { Portal.Packages.Push("webshop.api", version); Portal.Packages.Push("webshop.mail", version); }
        await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0", ["Webshop.Mail"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"), ("webshop.mail", "1.0.0"));

        var broken = await StartAsync(http, new() { ["webshop.mail"] = "1.1.0" });
        await LogAsync(broken.Id, "NU1101: Unable to find package\n");
        await EndAsync(broken.Id, null, null, "The runner operation failed. See its build log.");
        var failed = await DoneAsync(http, broken.Id);
        Assert.Equal((BuildStatus.Failed, BuildStep.Resolve, null), (failed.Status, failed.Step, failed.Image));
        Assert.Contains("log", failed.Error);
        Assert.Equal("NU1101: Unable to find package\n", await http.GetStringAsync($"{Builds}/{broken.Id}/log", Stop));

        Assert.Equal([new("webshop.api", "1.1.0"), new("webshop.mail", "1.0.0")], (await StartAsync(http, new() { ["webshop.api"] = "1.1.0" })).Packages);
    }

    [Fact]
    public async Task One_build_of_a_project_at_a_time()
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "1.0.0");
        // Both start from the same image, so the last one would undo the other.
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "1.0.0" }), Stop)));
        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Accepted);
        foreach (var answer in answers.Where(answer => answer.StatusCode != HttpStatusCode.Accepted)) await RefusedAsync(answer, HttpStatusCode.Conflict, "busy");
        Assert.Single((await http.GetFromJsonAsync<Build[]>(Builds, Stop))!);
    }

    [Fact]
    public async Task A_build_ends_when_the_project_changes_or_when_nothing_happens_for_hours()
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "1.0.0");
        var changed = await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
        await InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).ExecuteUpdateAsync(set => set.SetProperty(row => row.Revision, row => row.Revision + 1), Stop));
        await ResolveAsync(changed.Id, ("webshop.api", "1.0.0"));
        Assert.Contains("changed the settings", (await DoneAsync(http, changed.Id)).Error);

        // The same goes for a later step.
        var later = await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
        await ResolveAsync(later.Id, ("webshop.api", "1.0.0"));
        await StepAsync(http, later.Id, BuildStep.Build);
        await InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).ExecuteUpdateAsync(set => set.SetProperty(row => row.Revision, row => row.Revision + 1), Stop));
        await EndAsync(later.Id, OperationKind.Build, new(Image: "sha256:local"));
        Assert.Contains("changed the settings", (await DoneAsync(http, later.Id)).Error);

        // Its step can't publish anything later either.
        var stuck = await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
        await InDatabaseAsync(db => db.ProjectBuilds.Where(row => row.Id == stuck.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.RequestedUtc, DateTime.UtcNow.AddHours(-3)), Stop));
        Assert.Contains("more than 2 hours", (await DoneAsync(http, stuck.Id)).Error);
        Assert.Equal(OperationStatus.Failed, (await OperationAsync(stuck.Id)).Status);
        await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
    }

    [Fact]
    public async Task A_portal_that_was_away_for_hours_starts_no_other_step_but_keeps_what_is_published()
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "1.0.0");
        var resolved = new OperationResult(Plan: JsonSerializer.SerializeToElement(new { packages = new[] { new { id = "webshop.api", version = "1.0.0" } } }));
        foreach (var last in new[] { OperationKind.Plan, OperationKind.Build, OperationKind.Publish })
        {
            var build = await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
            await EndAsync(build.Id, OperationKind.Plan, resolved, late: last == OperationKind.Plan);
            if (last != OperationKind.Plan)
            {
                await StepAsync(http, build.Id, BuildStep.Build);
                await EndAsync(build.Id, OperationKind.Build, new(Image: "sha256:local"), late: last == OperationKind.Build);
            }
            if (last == OperationKind.Publish)
            {
                await StepAsync(http, build.Id, BuildStep.Publish);
                await EndAsync(build.Id, OperationKind.Publish, new(Image: Image("1"), Digest: "sha256:" + new string('1', 64)), late: true);
            }
            var done = await DoneAsync(http, build.Id);
            if (last == OperationKind.Publish) Assert.Equal((BuildStatus.Succeeded, Image("1")), (done.Status, done.Image));
            else Assert.Contains("more than 2 hours", done.Error);
            var step = await InDatabaseAsync(db => db.ProjectBuilds.Where(row => row.Id == build.Id).Select(row => row.OperationId).SingleAsync(Stop));
            Assert.Equal(last, (await OperationAsync(step)).Kind);
            Assert.False(await InDatabaseAsync(db => db.Operations.AnyAsync(row => row.ParentId == step, Stop)));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_build_does_not_undo_an_image_that_somebody_published_in_the_meantime(bool done)
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "1.0.0");
        var first = await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"));
        var second = await StartAsync(http, new() { ["Webshop.Api"] = "1.0.0" });
        await ResolveAsync(second.Id, ("webshop.api", "1.0.0"));
        await StepAsync(http, second.Id, BuildStep.Build);

        // Somebody publishes in the portal, from their own review.
        var (plan, made) = (await OperationAsync(await ReviewAsync(first.Id)), Guid.NewGuid());
        Operation Portals(Guid id, Guid parent, OperationKind kind, bool completed) => new()
        {
            OrganizationId = Acme.Id, ProjectId = project, Id = id, ParentId = parent, PackageId = plan.PackageId, Kind = kind, InputJson = plan.InputJson, ResultJson = completed ? "{}" : null,
            Status = completed ? OperationStatus.Succeeded : OperationStatus.Running, CompletedUtc = completed ? DateTime.UtcNow : null
        };
        await Portal.SaveAsync(Portals(made, plan.Id, OperationKind.Build, true), Portals(Guid.NewGuid(), made, OperationKind.Publish, done));

        await EndAsync(second.Id, OperationKind.Build, new(Image: "sha256:local"));
        Assert.Contains("published another image", (await DoneAsync(http, second.Id)).Error);
    }

    [Fact]
    public async Task A_new_version_comes_from_the_feed_that_the_project_uses_now()
    {
        using var http = await PipelineAsync();
        Portal.Packages.Push("webshop.api", "1.0.0");
        await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"));
        // The version before came from another feed.
        const string old = "https://old.example/index.json";
        await Portal.SaveAsync(new WorkspaceResource { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Kind = ResourceKind.Feed, Name = "A retired feed", NameKey = "A RETIRED FEED", Address = old });
        var plan = await InDatabaseAsync(db => db.Operations.Where(row => row.ProjectId == project && row.Kind == OperationKind.Plan).Select(row => row.InputJson).SingleAsync(Stop));
        await InDatabaseAsync(db => db.Operations.Where(row => row.ProjectId == project && row.Kind == OperationKind.Plan).ExecuteUpdateAsync(set => set.SetProperty(row => row.InputJson, plan.Replace(SimulatedFeed.Address, old)), Stop));

        Portal.Packages.Push("webshop.api", "1.1.0");
        Portal.Packages.Push("webshop.api", "1.1.0", "other", old);
        var second = await StartAsync(http, new() { ["Webshop.Api"] = "1.1.0" });
        Assert.Equal(SimulatedFeed.Address, await SourceAsync("1.1.0"));
        await EndAsync(second.Id, null, null, "Stopped by the test.");
        await DoneAsync(http, second.Id);

        // That other feed still helps with a version that only it has. The tests share the feeds, so no other test may use this version.
        Portal.Packages.Push("webshop.api", "1.1.1", address: old);
        await StartAsync(http, new() { ["Webshop.Api"] = "1.1.1" });
        Assert.Equal(old, await SourceAsync("1.1.1"));

        Task<string?> SourceAsync(string version) => InDatabaseAsync(db => db.Packages.Where(row => row.ProjectId == project && row.Version == version).Select(row => row.SourceFeed).SingleAsync(Stop));
    }

    [Fact]
    public async Task A_build_doesnt_undo_an_image_that_was_published_while_it_got_its_packages()
    {
        using var http = await PipelineAsync();
        foreach (var version in new[] { "1.0.0", "1.1.0" }) { Portal.Packages.Push("webshop.api", version); Portal.Packages.Push("webshop.mail", version); }
        var first = await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0", ["Webshop.Mail"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"), ("webshop.mail", "1.0.0"));
        // With an open review, a build leaves the project itself as it is.
        await ReviewAsync(first.Id);

        using var pause = Portal.Packages.Hold("webshop.mail", "1.1.0");
        var slow = http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Mail"] = "1.1.0" }), Stop);
        await pause.Reached.WaitAsync(Stop);
        await FinishAsync(http, new() { ["Webshop.Api"] = "1.1.0" }, "2", ("webshop.api", "1.1.0"), ("webshop.mail", "1.0.0"));
        pause.Dispose();
        await RefusedAsync(await slow, HttpStatusCode.Conflict, "busy");
        Assert.Equal([new("webshop.api", "1.1.0"), new("webshop.mail", "1.1.0")], (await StartAsync(http, new() { ["Webshop.Mail"] = "1.1.0" })).Packages);
    }

    [Fact]
    public async Task Somebody_who_reviews_other_packages_in_the_portal_keeps_that_review()
    {
        using var http = await PipelineAsync();
        foreach (var version in new[] { "1.0.0", "1.1.0", "1.2.0" }) Portal.Packages.Push("webshop.api", version);
        var first = await FinishAsync(http, new() { ["Webshop.Api"] = "1.0.0" }, "1", ("webshop.api", "1.0.0"));
        Assert.Equal(first.Id, await ShownAsync());

        var review = await ReviewAsync(first.Id);
        await FinishAsync(http, new() { ["Webshop.Api"] = "1.1.0" }, "2", ("webshop.api", "1.1.0"));
        Assert.Equal(review, await ShownAsync());
        // The image that was published since is newer than the review.
        var third = await StartAsync(http, new() { ["Webshop.Api"] = "1.2.0" });
        Assert.Equal(third.Id, await ShownAsync());

        Task<Guid?> ShownAsync() => InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).Select(row => row.ProfilePlanId).SingleAsync(Stop));
    }

    [Fact]
    public async Task A_pipeline_can_upload_the_package_itself()
    {
        using var http = await PipelineAsync(withFeed: false);
        var package = SimulatedFeed.Pack("Webshop.Api", "3.0.0");
        Assert.Equal(new("webshop.api", "3.0.0"), await (await UploadAsync(http, package)).Content.ReadFromJsonAsync<ProjectPackage>(Stop));
        // Sending the same file again changes nothing, but another file with this version would.
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(http, package)).StatusCode);
        await RefusedAsync(await UploadAsync(http, SimulatedFeed.Pack("Webshop.Api", "3.0.0", "other")), HttpStatusCode.Conflict, "package-differs");
        await RefusedAsync(await UploadAsync(http, "no package"u8.ToArray()), HttpStatusCode.BadRequest, "invalid-package");
        Assert.Equal([new("webshop.api", "3.0.0")], (await StartAsync(http, new() { ["Webshop.Api"] = "3.0.0" })).Packages);
    }

    [Fact]
    public async Task A_build_that_cant_start_says_what_to_do()
    {
        using var http = await PipelineAsync();
        await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(), Stop), HttpStatusCode.Conflict, "no-packages");
        foreach (var (id, version) in new[] { ("Webshop Api", "1.0.0"), ("Webshop.Api", "latest"), ("Webshop.Api", null!) })
            await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(new() { [id] = version }), Stop), HttpStatusCode.BadRequest, "invalid-package");
        await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "1.0.0", ["webshop.api"] = "1.1.0" }), Stop), HttpStatusCode.BadRequest, "invalid-package");
        await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "9.9.9" }), Stop), HttpStatusCode.Conflict, "unknown-package");
        await RefusedAsync(await http.PostAsJsonAsync(Builds, new { versions = "1.0.0" }, Stop), HttpStatusCode.BadRequest, "invalid-request");
        Portal.Packages.Broken = true;
        try { await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "9.9.9" }), Stop), HttpStatusCode.ServiceUnavailable, "feed-unreachable"); }
        finally { Portal.Packages.Broken = false; }
        await InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).ExecuteUpdateAsync(set => set.SetProperty(row => row.RegistryId, (Guid?)null), Stop));
        await RefusedAsync(await http.PostAsJsonAsync(Builds, new StartBuild(new() { ["Webshop.Api"] = "1.0.0" }), Stop), HttpStatusCode.Conflict, "no-registry");
        await RefusedAsync(await http.GetAsync($"{Builds}/{Guid.NewGuid()}", Stop), HttpStatusCode.NotFound, "unknown-build");
        await RefusedAsync(await http.GetAsync($"{Builds}/{Guid.NewGuid()}/log", Stop), HttpStatusCode.NotFound, "unknown-build");
    }

    [Fact]
    public async Task Publishing_takes_its_own_permission_and_a_limited_key_only_builds_its_own_project()
    {
        using var http = await PipelineAsync();
        using var builder = await KeyAsync("builder", [Permission.ProjectsRead, Permission.ImagesBuild]);
        await RefusedAsync(await http.PostAsJsonAsync("/api/v1/projects/other/builds", new StartBuild(), Stop), HttpStatusCode.NotFound, "unknown-project");
        await RefusedAsync(await builder.PostAsJsonAsync(Builds, new StartBuild(), Stop), HttpStatusCode.Forbidden, "missing-permission");
        await Portal.SaveAsync(new ImageProject { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Name = "Other", BaseImage = "host", ShellSettings = "{}" });
        using var limited = await KeyAsync("limited", Pipeline, projects: ["other"]);
        await RefusedAsync(await limited.PostAsJsonAsync(Builds, new StartBuild(), Stop), HttpStatusCode.NotFound, "unknown-project");
    }

    private async Task<Guid> ReviewAsync(Guid build)
    {
        var review = Guid.NewGuid();
        var plan = await OperationAsync(build);
        await Portal.SaveAsync(new Operation { OrganizationId = Acme.Id, ProjectId = project, Id = review, PackageId = plan.PackageId, Kind = OperationKind.Plan, Status = OperationStatus.Succeeded, InputJson = plan.InputJson });
        await InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).ExecuteUpdateAsync(set => set.SetProperty(row => row.ProfilePlanId, review), Stop));
        return review;
    }

    private async Task<HttpClient> PipelineAsync(bool withFeed = true)
    {
        var (registry, host) = (Guid.NewGuid(), Guid.NewGuid());
        await Portal.SaveAsync(
            new WorkspaceResource { OrganizationId = Acme.Id, Id = registry, Kind = ResourceKind.Registry, Name = "Images", NameKey = "IMAGES", Address = "registry.example" },
            new WorkspaceResource { OrganizationId = Acme.Id, Id = host, Kind = ResourceKind.BaseImage, Name = "Host", NameKey = "HOST", Address = "mcr.microsoft.com/dotnet/aspnet:10.0" },
            new WorkspaceResource { OrganizationId = Acme.Id, Id = feed, Kind = ResourceKind.Feed, Name = "Acme packages", NameKey = "ACME PACKAGES", Address = SimulatedFeed.Address },
            new ImageProject
            {
                OrganizationId = Acme.Id, Id = project, Name = "Webshop API", BaseImageId = host, BaseImage = "mcr.microsoft.com/dotnet/aspnet:10.0", ShellSettings = "{}",
                RegistryId = registry, Repository = "acme/webshop-api", FeedId = withFeed ? feed : null
            });
        return await KeyAsync("pipeline", Pipeline);
    }

    private static string Image(string digit) => $"registry.example/acme/webshop-api@sha256:{new string(digit[0], 64)}";

    private static Task<HttpResponseMessage> UploadAsync(HttpClient http, byte[] file) =>
        http.PostAsync("/api/v1/projects/webshop-api/packages", new ByteArrayContent(file) { Headers = { ContentType = new("application/octet-stream") } }, Stop);

    private static async Task<Build> StartAsync(HttpClient http, Dictionary<string, string> packages)
    {
        var answer = await http.PostAsJsonAsync(Builds, new StartBuild(packages), Stop);
        Assert.True(answer.StatusCode == HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<Build>(Stop))!;
    }

    private async Task<Build> FinishAsync(HttpClient http, Dictionary<string, string> packages, string digit, params (string Id, string Version)[] resolved)
    {
        var build = await StartAsync(http, packages);
        await ResolveAsync(build.Id, resolved);
        await StepAsync(http, build.Id, BuildStep.Build);
        await EndAsync(build.Id, OperationKind.Build, new(Image: "sha256:local"));
        await StepAsync(http, build.Id, BuildStep.Publish);
        await PublishAsync(build.Id, digit);
        return await DoneAsync(http, build.Id);
    }

    private static Task<Build> StepAsync(HttpClient http, Guid build, BuildStep step) => UntilAsync(http, build, row => row.Step == step);
    private static Task<Build> DoneAsync(HttpClient http, Guid build) => UntilAsync(http, build, row => row.Status != BuildStatus.Running);

    private static async Task<Build> UntilAsync(HttpClient http, Guid build, Func<Build, bool> reached)
    {
        for (var attempt = 0; ; attempt++)
        {
            var row = (await http.GetFromJsonAsync<Build>($"{Builds}/{build}", Stop))!;
            if (reached(row)) return row;
            Assert.True(attempt < 100, $"The build stays at {row.Step}, {row.Status}.");
            await Task.Delay(200, Stop);
        }
    }

    private Task ResolveAsync(Guid build, params (string Id, string Version)[] packages) =>
        EndAsync(build, null, new(Plan: JsonSerializer.SerializeToElement(new { packages = packages.Select(row => new { id = row.Id, version = row.Version }) })));

    private Task PublishAsync(Guid build, string digit) => EndAsync(build, OperationKind.Publish, new(Image: Image(digit), Digest: "sha256:" + new string(digit[0], 64)));

    // The first step has the ID of the build.
    private async Task EndAsync(Guid build, OperationKind? kind, OperationResult? result, string? error = null, bool late = false)
    {
        var step = kind is null ? build : await InDatabaseAsync(db => db.ProjectBuilds.Where(row => row.Id == build && row.Step == kind).Select(row => row.OperationId).SingleAsync(Stop));
        await InDatabaseAsync(async db =>
        {
            // The portal looks every second, and may not see only one of these.
            await using var transaction = await db.Database.BeginTransactionAsync(Stop);
            if (late) await db.ProjectBuilds.Where(row => row.Id == build).ExecuteUpdateAsync(set => set.SetProperty(row => row.RequestedUtc, DateTime.UtcNow.AddHours(-3)), Stop);
            await db.Operations.Where(row => row.Id == step).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, error is null ? OperationStatus.Succeeded : OperationStatus.Failed).SetProperty(row => row.CompletedUtc, DateTime.UtcNow)
                .SetProperty(row => row.ResultJson, result == null ? null : PortalJson.Encode(result)).SetProperty(row => row.Error, error), Stop);
            await transaction.CommitAsync(Stop);
            return step;
        });
    }

    private async Task LogAsync(Guid operation, string text)
    {
        var folder = ((ArtifactPaths)Portal.Services.GetService(typeof(ArtifactPaths))!).Job(Acme.Id, project, operation);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "build.log"), text, Stop);
    }

    private Task<Operation> OperationAsync(Guid id) => InDatabaseAsync(db => db.Operations.AsNoTracking().SingleAsync(row => row.Id == id, Stop));
}
