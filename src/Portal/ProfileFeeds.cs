using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class ProfileFeeds
{
    internal sealed record Source(Guid Id, string Name, WorkspaceResource? Resource);
    private sealed record Matches(Guid FeedId, string Name, ConfiguredFeed.SearchHit[] Packages, string? Error);

    internal static async Task<Source[]> AvailableAsync(HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var sources = db.Resources.AsNoTracking().Where(r => r.OrganizationId == project.OrganizationId && r.Kind == ResourceKind.Feed);
        if (!http.Can(Permission.InfrastructureManage))
        {
            var assigned = PortalFeature.VisibleProjects(db, http.User).Where(p => p.OrganizationId == project.OrganizationId).Select(p => p.FeedId);
            sources = sources.Where(r => assigned.Contains(r.Id));
        }
        var rows = await sources.OrderBy(r => r.Name).ThenBy(r => r.Id).ToArrayAsync(ct);
        var list = rows.Select(r => new Source(r.Id, r.Name, r)).ToList();
        if (project.UsesLegacyBaseImage && project.FeedId is null && feed.IndexUrl is not null)
            list.Add(new(Guid.Empty, "Portal default feed", null));
        return list.ToArray();
    }

    internal static async Task<IResult> SearchAsync(string q, bool prerelease, Guid? feedId, string? selectedVersion, HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct)
    {
        if (q.Trim().Length is 0 or > 100) return Results.BadRequest(new { error = "Enter up to 100 characters to search." });
        var sources = await AvailableAsync(http, db, feed, ct);
        if (feedId.HasValue && !sources.Any(s => s.Id == feedId)) return Results.NotFound();
        NuGetVersion.TryParse(selectedVersion, out var selected);
        using var limit = new SemaphoreSlim(4);
        var matches = await Task.WhenAll(sources.Where(s => feedId is null || s.Id == feedId).Select(async source =>
        {
            await limit.WaitAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try { return new Matches(source.Id, source.Name, await feed.SearchAsync(q.Trim(), prerelease, source.Resource, timeout.Token, selected), null); }
            catch (NotSupportedException) { return new Matches(source.Id, source.Name, [], "Use an exact package ID for this feed."); }
            catch (Exception e) when (RunnerFeedEndpoints.IsFeedFailure(e, ct)) { return new Matches(source.Id, source.Name, [], "Feed search is unavailable."); }
            finally { limit.Release(); }
        }));
        return Results.Ok(matches);
    }
}
