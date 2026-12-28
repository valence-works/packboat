using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class ReleasingTests : ApiTests
{
    private const string Project = "webshop-api", Address = "/api/v1/projects/" + Project;
    private static readonly string[] Maintaining = [Permission.ProjectsRead, Permission.ProjectsMaintain];
    private readonly string repository = $"webshop-{Guid.NewGuid():N}";

    public ReleasingTests(PortalHost portal) : base(portal)
    {
        portal.Services.GetRequiredService<IConfiguration>()["Workspace:CredentialKey"] = Convert.ToBase64String(new byte[32]);
        portal.Releases.Broken = false;
    }

    [Fact]
    public async Task A_program_makes_an_image_stable_and_hears_when_the_registry_has_it()
    {
        var project = await ProjectAsync();
        var (first, second) = (await PublishAsync(project, "1.0.0"), await PublishAsync(project, "1.1.0"));
        var packboat = new PackboatClient(await KeyAsync("release", Maintaining));
        var before = await packboat.Projects.GetReleasesAsync(Project, Stop).OrThrow();
        Assert.Equal(($"acmeimages.azurecr.io/{repository}", null, false), (before.Repository, before.Stable, before.RegistryUnavailable));
        Assert.Equal([("webshop.api", "1.1.0", second), ("webshop.api", "1.0.0", first)], before.Images.Select(row => (row.Package, row.Version, row.Digest)));
        Assert.Empty(before.Changes);

        var waiting = packboat.Projects.MakeStableAsync(Project, new(first, ""), Stop);
        await WorkerAsync(project, () => Portal.Releases.Tag(repository, "stable", first));
        var change = await waiting.OrThrow();
        Assert.Equal((first, null, ChangeStatus.Succeeded, "release (key)"), (change.Digest, change.PreviousDigest, change.Status, change.RequestedBy));
        Assert.Equal(first, (await packboat.Projects.GetReleasesAsync(Project, Stop).OrThrow()).Stable);

        waiting = packboat.Projects.MakeStableAsync(Project, new(second), Stop);
        await WorkerAsync(project, () => { }, "The registry said no.");
        Assert.Equal(new Error("change-failed", "The registry said no."), (await waiting).Match(_ => null!, error => error));
        Assert.Equal([(second, first, ChangeStatus.Failed), (first, null, ChangeStatus.Succeeded)],
            (await packboat.Projects.GetReleasesAsync(Project, Stop).OrThrow()).Changes.Select(row => (row.Digest, row.PreviousDigest, row.Status)));
    }

    [Fact]
    public async Task An_image_does_not_become_stable_when_that_would_be_an_accident()
    {
        var project = await ProjectAsync();
        var (first, second) = (await PublishAsync(project, "1.0.0"), await PublishAsync(project, "1.1.0"));
        Portal.Releases.Tag(repository, "stable", first);
        using var http = await KeyAsync("release", Maintaining);
        using var reader = await KeyAsync("reader", [Permission.ProjectsRead]);
        Task<HttpResponseMessage> StableAsync(string digest, string? basedOn = null, HttpClient? by = null) => (by ?? http).PostAsJsonAsync(Address + "/stable", new MakeStable(digest, basedOn), Stop);

        await RefusedAsync(await StableAsync(second, by: reader), HttpStatusCode.Forbidden, "missing-permission");
        await RefusedAsync(await StableAsync(Portal.Releases.Push(repository, "somebody else's")), HttpStatusCode.Conflict, "unknown-image");
        await RefusedAsync(await StableAsync(first), HttpStatusCode.Conflict, "already-stable");
        await RefusedAsync(await StableAsync(second, ""), HttpStatusCode.Conflict, "changed");
        await RefusedAsync(await http.PostAsJsonAsync(Address + "/stable", new MakeStable(second, first, "acmeimages.azurecr.io/before"), Stop), HttpStatusCode.Conflict, "changed");
        Portal.Releases.Broken = true;
        await RefusedAsync(await StableAsync(second), HttpStatusCode.ServiceUnavailable, "registry-unavailable");
        Assert.True((await http.GetFromJsonAsync<ProjectReleases>(Address + "/releases", Stop))!.RegistryUnavailable);
        Portal.Releases.Broken = false;
        Assert.Equal(HttpStatusCode.Accepted, (await StableAsync(second, first)).StatusCode);
        await RefusedAsync(await StableAsync(second, first), HttpStatusCode.Conflict, "busy");
        await RefusedAsync(await http.GetAsync($"{Address}/stable/{Guid.NewGuid()}", Stop), HttpStatusCode.NotFound, "unknown-change");

        await InDatabaseAsync(db => db.Projects.Where(row => row.Id == project).ExecuteUpdateAsync(set => set.SetProperty(row => row.RegistryId, (Guid?)null), Stop));
        await RefusedAsync(await StableAsync(second), HttpStatusCode.Conflict, "no-registry");
        Assert.Null((await http.GetFromJsonAsync<ProjectReleases>(Address + "/releases", Stop))!.Repository);
    }

    [Fact]
    public async Task A_maintainer_of_one_project_decides_what_is_stable_there()
    {
        var project = await ProjectAsync();
        var image = await PublishAsync(project, "1.0.0");
        var (bo, ann) = (await MemberAsync("bo", BuiltInRole.Reader), await MemberAsync("ann", BuiltInRole.Owner));
        var admin = new PackboatClient(await KeyAsync("admin", [.. Maintaining, Permission.ProjectsManage]));
        using var browser = await PersonAsync(bo.Subject);
        var person = new PackboatClient(browser);
        Assert.Equal("missing-permission", Problem(await person.Projects.StartMakeStableAsync(Project, new(image), Stop)));

        for (var twice = 0; twice < 2; twice++) await admin.Projects.AddMaintainerAsync(Project, bo.Id, Stop).OrThrow();
        await admin.Projects.AddMaintainerAsync(Project, ann.Id, Stop).OrThrow();
        Assert.Equal([new(ann.Id, "ann", true), new(bo.Id, "bo", false)], (await admin.Projects.ListMaintainersAsync(Project, Stop)).OrThrow());
        var started = await person.Projects.StartMakeStableAsync(Project, new(image), Stop).OrThrow();
        Assert.Equal(("bo", ChangeStatus.Running), (started.RequestedBy, started.Status));
        // Another project stays somebody else's.
        await Portal.SaveAsync(new ImageProject { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Name = "Other", BaseImage = "host", ShellSettings = "{}" });
        var watch = new SaveAutomaticBuilds("Webshop.Api", "[1.0,2.0)");
        Assert.Equal("no-feed", Problem(await person.Projects.BuildAutomaticallyAsync(Project, watch, Stop)));
        await person.Projects.StopBuildingAutomaticallyAsync(Project, ct: Stop).OrThrow();
        Assert.Equal("missing-permission", Problem(await person.Projects.BuildAutomaticallyAsync("other", watch, Stop)));
        Assert.Equal("missing-permission", Problem(await person.Projects.StopBuildingAutomaticallyAsync("other", ct: Stop)));
        Assert.Equal("missing-permission", Problem(await person.Projects.StartMakeStableAsync("other", new(image), Stop)));
        // Maintaining a project is not choosing its maintainers.
        Assert.Equal("missing-permission", Problem(await person.Projects.AddMaintainerAsync(Project, bo.Id, Stop)));

        for (var twice = 0; twice < 2; twice++) await admin.Projects.RemoveMaintainerAsync(Project, bo.Id, Stop).OrThrow();
        Assert.Equal("missing-permission", Problem(await person.Projects.StartMakeStableAsync(Project, new(image), Stop)));
        Assert.Equal("by-role", Problem(await admin.Projects.RemoveMaintainerAsync(Project, ann.Id, Stop)));
        Assert.Equal("unknown-member", Problem(await admin.Projects.AddMaintainerAsync(Project, Guid.NewGuid(), Stop)));
        var manager = new PackboatClient(await KeyAsync("manager", [Permission.ProjectsRead, Permission.ProjectsManage]));
        Assert.Equal("missing-permission", Problem(await manager.Projects.AddMaintainerAsync(Project, bo.Id, Stop)));
    }

    private async Task<Guid> ProjectAsync()
    {
        var (registry, project) = (Guid.NewGuid(), Guid.NewGuid());
        await Portal.SaveAsync(new WorkspaceResource
        {
            OrganizationId = Acme.Id, Id = registry, Kind = ResourceKind.Registry, Name = "Images", NameKey = "IMAGES", Address = "acmeimages.azurecr.io",
            Credential = Portal.Services.GetRequiredService<WorkspaceCredentials>().Protect(Acme.Id, registry, "pusher", "secret")
        }, new ImageProject
        {
            OrganizationId = Acme.Id, Id = project, Name = "Webshop API", BaseImage = "mcr.microsoft.com/dotnet/aspnet:10.0", ShellSettings = "{}", RegistryId = registry, Repository = repository
        });
        return project;
    }

    /// <summary>What a review, a build and a publication leave behind.</summary>
    private async Task<string> PublishAsync(Guid project, string version)
    {
        var digest = Portal.Releases.Push(repository, version);
        var (package, plan, build) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var resolved = JsonSerializer.SerializeToElement(new { baseImageDigest = "sha256:base", packages = new[] { new { id = "webshop.api", version } } });
        Operation Step(Guid id, Guid? parent, OperationKind kind, OperationResult result) => new()
        {
            OrganizationId = Acme.Id, ProjectId = project, Id = id, ParentId = parent, PackageId = package, Kind = kind, Status = OperationStatus.Succeeded, CompletedUtc = DateTime.UtcNow,
            InputJson = PortalJson.Encode(new OperationInput(Acme.Id, project, id, package, kind, parent, "webshop.api", version, "", "host", "{}", "linux/amd64")), ResultJson = PortalJson.Encode(result)
        };
        await Portal.SaveAsync(new PackageVersion { OrganizationId = Acme.Id, ProjectId = project, Id = package, PackageId = "webshop.api", Version = version, Sha512 = "" },
            Step(plan, null, OperationKind.Plan, new(Plan: resolved)), Step(build, plan, OperationKind.Build, new(Image: "sha256:local")),
            Step(Guid.NewGuid(), build, OperationKind.Publish, new(Image: $"acmeimages.azurecr.io/{repository}@{digest}", Digest: digest)));
        return digest;
    }

    /// <summary>Does what the worker does with the change that waits.</summary>
    private async Task WorkerAsync(Guid project, Action write, string? error = null)
    {
        for (var attempt = 0; !await InDatabaseAsync(db => db.StablePromotions.AnyAsync(row => row.ProjectId == project && row.CompletedUtc == null, Stop)); attempt++)
        {
            Assert.True(attempt < 100, "Nobody asked for a change.");
            await Task.Delay(50, Stop);
        }
        write();
        await InDatabaseAsync(db => db.StablePromotions.Where(row => row.ProjectId == project && row.CompletedUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.CompletedUtc, DateTime.UtcNow).SetProperty(row => row.Error, error), Stop));
    }
}
