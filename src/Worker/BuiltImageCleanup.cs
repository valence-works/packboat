using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// A build leaves archives of its image on the disk, which take hundreds of megabytes. Once the image is in a registry, nothing reads
/// them again. An image that nobody published yet stays, however old it is.
/// </summary>
internal sealed class BuiltImageCleanup(IServiceScopeFactory scopes, ArtifactPaths paths, ILogger<BuiltImageCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), paths, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Could not remove the archives of published images ({ErrorType}). Trying again tomorrow.", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static async Task RunAsync(PortalDb db, ArtifactPaths paths, CancellationToken ct)
    {
        var published = await db.Operations.Where(row => row.Kind == OperationKind.Publish && row.Status == OperationStatus.Succeeded && row.ParentId != null)
            .Select(row => new { row.OrganizationId, row.ProjectId, Build = row.ParentId!.Value }).ToListAsync(ct);
        foreach (var row in published)
        {
            var build = new DirectoryInfo(paths.Job(row.OrganizationId, row.ProjectId, row.Build));
            if (!build.Exists) continue;
            // The first one is what Packboat checked and published. The builder's own output is in the folder "distribution".
            foreach (var archive in build.EnumerateFiles("*.tar", SearchOption.AllDirectories).ToArray()) archive.Delete();
        }
    }
}
