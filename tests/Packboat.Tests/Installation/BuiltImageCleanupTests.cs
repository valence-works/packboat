using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

namespace Packboat.Tests.Installation;

public sealed class BuiltImageCleanupTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("packboat-cleanup-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task Only_the_archives_of_a_published_image_go()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new ArtifactPaths(Path.Combine(folder, "artifacts"));
        await using var db = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={Path.Combine(folder, "portal.db")}").Options);
        await db.Database.MigrateAsync(ct);
        var (organization, project) = (new Organization { Id = Guid.NewGuid(), Name = "Acme", Slug = "acme" }, Guid.NewGuid());
        var package = new PackageVersion { Id = Guid.NewGuid(), OrganizationId = organization.Id, ProjectId = project, PackageId = "Shop", Version = "1.0.0", Sha512 = "hash" };
        db.AddRange(organization, new ImageProject { Id = project, OrganizationId = organization.Id, Name = "Shop", BaseImage = "host", ShellSettings = "{}" }, package);
        var (published, failed, waiting) = (Build(OperationStatus.Succeeded), Build(OperationStatus.Failed), Build(null));
        await db.SaveChangesAsync(ct);

        await BuiltImageCleanup.RunAsync(db, paths, ct);

        Assert.Equal(["build.log", "distribution/receipt.json"], Files(published));
        foreach (var build in new[] { failed, waiting })
            Assert.Equal(["build.log", "distribution/application.oci.tar", "distribution/receipt.json", "verified-image.tar"], Files(build));

        string Build(OperationStatus? publication)
        {
            var build = Add(OperationKind.Build, null, OperationStatus.Succeeded);
            if (publication is { } status) Add(OperationKind.Publish, build, status);
            var job = paths.Job(organization.Id, project, build);
            Directory.CreateDirectory(Path.Combine(job, "distribution"));
            foreach (var file in new[] { "verified-image.tar", "build.log", "distribution/application.oci.tar", "distribution/receipt.json" }) File.WriteAllText(Path.Combine(job, file), "x");
            return job;
        }

        Guid Add(OperationKind kind, Guid? parent, OperationStatus status)
        {
            var row = new Operation { Id = Guid.NewGuid(), OrganizationId = organization.Id, ProjectId = project, PackageId = package.Id, ParentId = parent, Kind = kind, Status = status, InputJson = "{}", CreatedUtc = DateTime.UtcNow };
            db.Add(row);
            return row.Id;
        }

        static string[] Files(string job) => [.. Directory.EnumerateFiles(job, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(job, file)).Order(StringComparer.Ordinal)];
    }
}
