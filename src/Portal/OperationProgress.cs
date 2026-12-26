using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class OperationProgress
{
    private const int LogTailLimit = 16 * 1024;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConnectionLifetime = TimeSpan.FromMinutes(2);

    internal static IResult Watch(HttpContext http, PortalDb db, ArtifactStore artifacts, TimeProvider clock,
        string? operation, bool? log, string? kind, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var selectedId = operation is null ? (Guid?)null : Guid.TryParse(operation, out var id) ? id : Guid.Empty;
        var historyKind = Enum.TryParse<OperationKind>(kind, out var parsedKind) ? parsedKind : (OperationKind?)null;
        http.Response.Headers["X-Accel-Buffering"] = "no";
        return TypedResults.ServerSentEvents(WatchAsync(db, artifacts, clock, http.User, project, selectedId, historyKind, log == true, ct));
    }

    private static async IAsyncEnumerable<SseItem<string>> WatchAsync(PortalDb db, ArtifactStore artifacts,
        TimeProvider clock, ClaimsPrincipal user, ImageProject project, Guid? selectedId, OperationKind? historyKind, bool includeLog,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var start = clock.GetTimestamp();
        var lastSent = start;
        string? previous = null;
        using var timer = new PeriodicTimer(RefreshInterval, clock);
        do
        {
            if (clock.GetElapsedTime(start) >= ConnectionLifetime || await SignedIn.IsEndedAsync(db, user, ct) ||
                !await PortalFeature.VisibleProjects(db, user).AnyAsync(
                    x => x.OrganizationId == project.OrganizationId && x.Id == project.Id, ct)) yield break;

            var payload = PortalJson.Encode(await ReadAsync(db, artifacts, project, selectedId, historyKind, includeLog, ct));
            if (payload != previous)
            {
                previous = payload;
                lastSent = clock.GetTimestamp();
                yield return new SseItem<string>(payload, "work") { ReconnectionInterval = RefreshInterval };
            }
            else if (clock.GetElapsedTime(lastSent) >= KeepAliveInterval)
            {
                lastSent = clock.GetTimestamp();
                yield return new SseItem<string>("", "heartbeat");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private static async Task<WorkSnapshot> ReadAsync(PortalDb db, ArtifactStore artifacts, ImageProject project,
        Guid? selectedId, OperationKind? historyKind, bool includeLog, CancellationToken ct)
    {
        var operations = BuildEndpoints.ProjectOperations(db, project);
        var items = from operation in operations
            join package in db.Packages on new { operation.OrganizationId, operation.ProjectId, Id = operation.PackageId }
                equals new { package.OrganizationId, package.ProjectId, package.Id }
            select new { operation.Id, operation.Kind, operation.Status, operation.Stage, operation.CreatedUtc,
                operation.CompletedUtc, operation.AutomaticBaselineId, package.PackageId, package.Version,
                Review = operation.AutomaticBaselineId != null && operation.Kind == OperationKind.Plan ? operation.ResultJson : null };
        var active = await items.Where(x => x.Status != OperationStatus.Succeeded && x.Status != OperationStatus.Failed)
            .OrderBy(x => x.CreatedUtc).ThenBy(x => x.Id).ToListAsync(ct);
        var completed = items.Where(x => x.Status == OperationStatus.Succeeded || x.Status == OperationStatus.Failed);
        var recent = await completed.OrderByDescending(x => x.CompletedUtc ?? x.CreatedUtc).ThenBy(x => x.Id).Take(10).ToListAsync(ct);
        if (historyKind is { } kind)
            recent.AddRange(await completed.Where(x => x.Kind == kind)
                .OrderByDescending(x => x.CreatedUtc).ThenBy(x => x.Id).Take(10).ToListAsync(ct));
        var work = active.Concat(recent).DistinctBy(x => x.Id).ToArray();
        if (selectedId is null && historyKind is { } selectedKind)
            selectedId = work.Where(x => x.Kind == selectedKind)
                .OrderByDescending(x => x.CreatedUtc).ThenBy(x => x.Id).FirstOrDefault()?.Id;
        var summaries = work.Select(x => new WorkItem(x.Id, x.Kind.ToString(),
            x.Status.ToString(), x.Stage?.ToString(), Utc(x.CreatedUtc), x.PackageId, x.Version,
            x.AutomaticBaselineId is not null, x.Review is { } result &&
                PortalJson.Decode<OperationResult>(result).AutomaticReviewReason is not null)).ToArray();
        var selected = selectedId is { } id ? await operations.SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        var log = includeLog && selected is not null
            ? await ReadLogAsync(artifacts, selected, ct) : null;
        return new WorkSnapshot(summaries, selected is null ? null : OperationDetails.From(selected), log);
    }

    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private static async Task<LogTail> ReadLogAsync(ArtifactStore artifacts, Operation operation, CancellationToken ct)
    {
        await using var stream = await artifacts.OpenAsync(operation.OrganizationId, operation.ProjectId, operation.Id, "build.log", ct);
        if (stream is null) return new LogTail("", false);
        var length = stream.Length;
        var size = (int)Math.Min(length, LogTailLimit);
        stream.Position = length - size;
        var buffer = new byte[size];
        var read = await stream.ReadAtLeastAsync(buffer, size, false, ct);
        return new LogTail(Encoding.UTF8.GetString(buffer.AsSpan(0, read)), length > size);
    }

    private sealed record WorkSnapshot(WorkItem[] Items, OperationDetails? Selected, LogTail? Log);
    private sealed record WorkItem(Guid Id, string Kind, string Status, string? Stage, DateTime CreatedUtc, string PackageId, string Version,
        bool Automatic, bool NeedsExplicitBuild);
    private sealed record LogTail(string Text, bool Truncated);
}

internal sealed record OperationDetails(Guid Id, Guid? ParentId, string Kind, string Status, string? Stage,
    string? ExternalExecutionId, string? Error, OperationResult? Result, Guid PackageId, Guid? AutomaticBaselineId,
    string? RootPackageId, IReadOnlyList<string>? DirectPackageIds, string? ShellSettings, bool IsProfile,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool PublicationDeferred)
{
    internal static OperationDetails From(Operation operation)
    {
        var result = operation.ResultJson is null ? null : PortalJson.Decode<OperationResult>(operation.ResultJson);
        var input = PortalJson.Decode<OperationInput>(operation.InputJson);
        return new(operation.Id, operation.ParentId, operation.Kind.ToString(), operation.Status.ToString(),
            operation.Stage?.ToString(), operation.ExternalExecutionId, operation.Error, result,
            operation.PackageId, operation.AutomaticBaselineId, result?.Plan is null ? null : input.NuGetId,
            result?.Plan is null ? null : input.DirectPackages().Select(p => p.NuGetId).ToArray(),
            result?.Plan is null ? null : input.ShellSettings, input.AdditionalPackages is not null, input.PublicationDeferred);
    }
}
