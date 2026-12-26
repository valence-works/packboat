using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class ConnectedServiceRunEndpoints
{
    private sealed record Service(string Image, string Before, string After, string Volume);
    private sealed record Services(Service Orchard, Service Postgres, Service Kuma);
    private sealed record Heartbeat(string Phase, int Id, string Status, string ObservedUtc);
    private sealed record DrillSample(int Id, string Status, string ObservedUtc, string CheckedUtc, string ContainerId, string ContainerState, string Blog);
    private sealed record Incident(string Kind, string DesiredState, int IntervalSeconds, DrillSample[] Samples);
    private sealed record Observation(int SchemaVersion, Guid RunId, string StartedUtc, string CompletedUtc, string Platform,
        Services Services, string Route, int TablesBefore, int TablesAfter, Heartbeat[] Heartbeats,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Incident? Incident = null);

    private static readonly JsonSerializerOptions Schema = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 8
    };

    private const int MaxBodyBytes = 8192;
    private const string OrchardImage = "orchardproject/orchardcore-cms-linux@sha256:e07ef83b08db727bcfb024b9ed5a1f3650c0146835498a29206fa5a0c89756d2";
    private const string PostgresImage = "postgres@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9";
    private const string KumaAmd64 = "louislam/uptime-kuma@sha256:42cb991ea7745dfe700576731794746bc625b7a694ebd2eb0c7e75cd3c120a2f";
    private const string KumaArm64 = "louislam/uptime-kuma@sha256:40531fec1d263ba23e07325de2fe32a21a9631e058e2393de9afd5f92a0dacc7";

    public static void MapConnectedServiceRuns(this RouteGroupBuilder system)
    {
        var group = system.MapGroup("/connected-service-runs");
        group.MapGet("", (Guid org, PortalDb db, CancellationToken ct) =>
            db.ConnectedServiceRuns.AsNoTracking().Where(run => run.OrganizationId == org)
                .OrderByDescending(run => run.CompletedUtc).ThenBy(run => run.RunId)
                .Select(run => new { run.RunId, run.CompletedUtc, run.Platform }).ToListAsync(ct));

        group.MapGet("/{runId:guid}", async (Guid org, Guid runId, PortalDb db, CancellationToken ct) =>
            await ReadAsync(org, runId, db, ct) is { } observation
                ? Results.Text(observation, "application/json") : Results.NotFound());
        group.MapGet("/{runId:guid}/impact", async (Guid org, Guid runId, PortalDb db, CancellationToken ct) =>
            await ReadAsync(org, runId, db, ct) is { } observation
                ? Results.Ok(Impact(JsonSerializer.Deserialize<Observation>(observation, Schema)!)) : Results.NotFound());
        group.MapPost("", RecordAsync).RequirePermission(Permission.InfrastructureManage);
    }

    private static Task<string?> ReadAsync(Guid org, Guid runId, PortalDb db, CancellationToken ct) =>
        db.ConnectedServiceRuns.AsNoTracking().Where(row => row.OrganizationId == org && row.RunId == runId)
            .Select(row => row.Observation).SingleOrDefaultAsync(ct);

    private static async Task<IResult> RecordAsync(Guid org, HttpRequest request, PortalDb db, CancellationToken ct)
    {
        if (!request.HasJsonContentType()) return Results.StatusCode(415);
        if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(413);
        var buffer = new byte[MaxBodyBytes + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (length > MaxBodyBytes) return Results.StatusCode(413);

        Observation? record;
        try
        {
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = Schema.MaxDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("incident", out var field) && field.ValueKind == JsonValueKind.Null) return Invalid();
            record = root.Deserialize<Observation>(Schema);
        }
        catch (JsonException) { return Invalid(); }
        if (record == null || !Valid(record, out var completed)) return Invalid();
        // Keep only the known fields, in their schema order. Reordered input keys and whitespace are immaterial.
        var canonical = JsonSerializer.Serialize(record, Schema);
        if (await ReadAsync(org, record.RunId, db, ct) is { } existing) return Replay(existing, canonical);

        db.ConnectedServiceRuns.Add(new() { OrganizationId = org, RunId = record.RunId, Platform = record.Platform,
            CompletedUtc = completed.UtcDateTime, Observation = canonical });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 } or
            SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            if (await ReadAsync(org, record.RunId, db, ct) is { } winner) return Replay(winner, canonical);
            throw;
        }
        return Results.Text(canonical, "application/json", statusCode: 201);
    }

    private static IResult Invalid() => Results.BadRequest(new { error = "Expected a complete v1 or v2 Orchard, PostgreSQL and Uptime Kuma qualification record." });

    private static IResult Replay(string existing, string incoming) => existing == incoming ? Results.Text(existing, "application/json") :
        Results.Conflict(new { error = "This run ID already has a different observation." });

    private static bool Valid(Observation run, out DateTimeOffset completed)
    {
        completed = default;
        if (run.SchemaVersion is not (1 or 2) || (run.SchemaVersion == 2) != (run.Incident is not null) || run.RunId == Guid.Empty || run.Route != "/health/live" ||
            run.Platform is not ("linux/amd64" or "linux/arm64") || run.TablesBefore <= 5 || run.TablesAfter != run.TablesBefore ||
            !Instant(run.StartedUtc, out var last) || !Instant(run.CompletedUtc, out completed) ||
            run.Heartbeats.Length != 4) return false;

        var prefix = $"pb-qualification-{run.RunId:D}-";
        var services = run.Services;
        var containers = new HashSet<string>(StringComparer.Ordinal);
        bool Qualified(Service service, string image, string suffix) =>
            service.Image == image && service.Volume == prefix + suffix && DockerId(service.Before) && DockerId(service.After) &&
            containers.Add(service.Before) && containers.Add(service.After);
        if (!Qualified(services.Orchard, OrchardImage, "app") || !Qualified(services.Postgres, PostgresImage, "pg") ||
            !Qualified(services.Kuma, run.Platform == "linux/amd64" ? KumaAmd64 : KumaArm64, "kuma")) return false;

        string[] phases = ["initial", "outage", "recovered", "reopened"];
        var lastId = 0;
        for (var i = 0; i < phases.Length; i++)
        {
            var beat = run.Heartbeats[i];
            if (beat is null || beat.Phase != phases[i] || beat.Status != (i == 1 ? "Down" : "Up") || beat.Id <= lastId ||
                !Instant(beat.ObservedUtc, out var at) || at < last || at > completed) return false;
            last = at;
            lastId = beat.Id;
        }
        if (run.Incident is not { } incident) return true;
        if (incident.Kind != "ProcessExitDrill" || incident.DesiredState != "Running" || incident.IntervalSeconds != 20 ||
            incident.Samples.Length != 3) return false;
        var lastCheck = last;
        for (var i = 0; i < incident.Samples.Length; i++)
        {
            var sample = incident.Samples[i];
            if (sample is null || sample.Id <= lastId || sample.Status != (i == 2 ? "Up" : "Down") ||
                sample.ContainerId != services.Orchard.After || sample.ContainerState is not ("running" or "exited") ||
                sample.Blog is not ("Unreachable" or "TitleVerified") || !Instant(sample.ObservedUtc, out var at) ||
                !Instant(sample.CheckedUtc, out var check) || at < last || check < at || check < lastCheck || check > completed) return false;
            last = at;
            lastCheck = check;
            lastId = sample.Id;
        }
        return true;
    }

    private static bool DockerId(string id) => id.Length == 64 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool Instant(string value, out DateTimeOffset at) => DateTimeOffset.TryParseExact(value,
        ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"], CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at);
}
