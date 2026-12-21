using System.Text.Json;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.Runner.LocalBerths;

namespace Nuplane.Portal.Runner;

internal static partial class LocalApplications
{
    // One retained container per placement. An unfinished switch always recovers toward Active.
    private sealed record Slot(string Container, string Grant);
    private sealed record SwitchState(Slot Active, Slot? Previous, string? Attempt, string? Message);

    private static string SwitchFile(ReleaseDatabase database) => Path.Combine(database.Folder, "switch.json");

    private static SwitchState? ReadSwitch(ReleaseDatabase database) => File.Exists(SwitchFile(database))
        ? PortalJson.Decode<SwitchState>(File.ReadAllText(SwitchFile(database))) : null;

    private static void SaveSwitch(ReleaseDatabase database, SwitchState state)
    {
        var path = SwitchFile(database);
        File.WriteAllText(path + ".tmp", PortalJson.Encode(state));
        File.Move(path + ".tmp", path, true);
    }

    private static async Task<IResult> SwitchAsync(string scope, LocalApplicationRequest input, ReleaseDatabase database,
        Profile profile, string profilePath, string settings, Dictionary<string, LocalApplicationImage> images, Instance current,
        Instance? previous, SwitchState? saved, string change, CancellationToken ct)
    {
        var command = input.Command;
        var source = current.Binding!;
        var destination = command.Database!.Value;
        var restoring = previous is not null;
        static IResult Stale() => Results.Ok(new { error = "The running deployment or approved settings changed. Refresh and review again." });

        Task<ReleaseDatabase.Resolution?> Resolve(Guid id, bool existing, bool materialize, CancellationToken token) =>
            database.ResolveAsync(input with { Command = command with { Database = id } }, "sha256:" + Hash(settings),
                profile.RequiredSettings!, profile.ConnectionVariable!, materialize, token, current.Container, existing);

        var from = await Resolve(source.Id, true, false, ct);
        var to = await Resolve(destination, restoring, false, ct);
        if (from is null || PortalJson.Encode(from.Selection) != PortalJson.Encode(source) ||
            saved is not null && saved.Active.Grant != Hash(from.Fingerprint)) return Stale();
        if (to is null || to.Selection.Name == source.Name)
            return Results.Ok(new { error = "Choose an approved empty database or restore the retained deployment." });
        if (restoring && (saved!.Previous!.Grant != Hash(to.Fingerprint) ||
            PortalJson.Encode(to.Selection) != PortalJson.Encode(previous!.Binding))) return Stale();

        var approval = Hash(PortalJson.Encode(new { change, input.ProjectRevision, input.Images, from = from.Fingerprint,
            to = to.Fingerprint, restoring }));
        if (command.Action == "review-change")
            return Results.Ok(new { approval, binding = to.Selection, restoring, instances = new[] { current } });
        if (command.Approval != approval) return Stale();

        // Finish independently of a disconnected browser once the operator confirms.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        var token = limit.Token;
        var confirmed = await Resolve(destination, restoring, !restoring, token);
        if (confirmed?.Fingerprint != to.Fingerprint || (await Resolve(source.Id, true, false, token))?.Fingerprint != from.Fingerprint ||
            await File.ReadAllTextAsync(profilePath, token) != settings) return Stale();
        var live = await InspectAsync(scope, input, token);
        if (live.Length != (restoring ? 2 : 1) || !live.Any(i => i.Container == current.Container && i.Started == current.Started && i.State == "Ready") ||
            restoring && !live.Any(i => i.Container == previous!.Container && i.State == "Stopped" && i.Started == previous.Started))
            return Stale();

        var pending = new SwitchState(new(current.Container, Hash(from.Fingerprint)), saved?.Previous, Guid.NewGuid().ToString("N"), null);
        SaveSwitch(database, pending);
        try
        {
            await StopAsync(current.Container, token);
            string next;
            if (previous is null)
            {
                await StartAsync(scope, pending.Attempt!, profile.Targets, images, confirmed, token, new Uri(current.Url).Port);
                next = (await OwnedAsync(scope, pending.Attempt, token)).Single();
            }
            else
            {
                next = previous.Container;
                await RequireAsync(["container", "start", next], "Could not restart retained container.", token);
            }
            await WaitReadyAsync(scope, input, next, token);
            var message = $"Changed {source.Name} to {to.Selection.Name}. The previous database is available for restore.";
            SaveSwitch(database, new(new(next, Hash(to.Fingerprint)), pending.Active, null, message));
            return Results.Ok(new { message });
        }
        catch (Exception ex) when (SwitchFailure(ex))
        {
            return await RecoverAsync(scope, input, database, pending);
        }
    }

    private static bool SwitchFailure(Exception ex) => ex is IOException or InvalidOperationException or OperationCanceledException
        or InvalidDataException or ArgumentException or JsonException or KeyNotFoundException or UnauthorizedAccessException
        or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception;

    private static Task<DockerOutput> StopAsync(string id, CancellationToken ct) =>
        RequireAsync(["container", "stop", "-t", "20", id], "Could not stop deployment.", ct);

    private static async Task WaitReadyAsync(string scope, LocalApplicationRequest input, string id, CancellationToken ct)
    {
        while (true)
        {
            var instance = (await InspectAsync(scope, input, ct)).Single(i => i.Container == id);
            if (instance.State == "Ready") return;
            if (instance.State == "Stopped") throw new InvalidOperationException();
            await Task.Delay(750, ct);
        }
    }

    private static async Task<IResult> RecoverAsync(string scope, LocalApplicationRequest input, ReleaseDatabase database, SwitchState pending)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = limit.Token;
        try
        {
            var owned = await InspectAsync(scope, input, token);
            var original = owned.Single(i => i.Container == pending.Active.Container);
            if (pending.Previous is not null)
            {
                var other = owned.Single(i => i.Container == pending.Previous.Container);
                if (other.State != "Stopped") await StopAsync(other.Container, token);
            }
            else
            {
                var created = await OwnedAsync(scope, pending.Attempt, token);
                if (created.Length > 0)
                    await RequireAsync(["container", "rm", "-f", "-v", .. created], "Failed to clean up replacement.", token);
            }
            if (original.State == "Stopped")
                await RequireAsync(["container", "start", original.Container], "Could not restart original deployment.", token);
            await WaitReadyAsync(scope, input, original.Container, token);
            var message = $"Change failed. Restored {original.Binding!.Name} and verified readiness. Check the target database before retrying.";
            SaveSwitch(database, pending with { Attempt = null, Message = message });
            return Results.Ok(new { message, recovered = true });
        }
        catch (Exception ex) when (SwitchFailure(ex))
        {
            return Results.Ok(new { error = "Recovery could not be verified. Check Docker and refresh to retry recovery." });
        }
    }
}
