using System.Text.Json;

namespace Nuplane.Portal;

/// <summary>What an owner has to know about the backup of an installation on one server. The packboat command writes the file with its state.</summary>
internal sealed class BackupWarning(IConfiguration configuration, TimeProvider clock)
{
    private sealed record State(DateTime? LastUtc, bool Damaged);

    /// <summary>Nothing when all is well, or when something else than the packboat command manages this installation.</summary>
    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        if (configuration["Portal:BackupStatus"] is not { Length: > 0 } file) return null;
        State? state = null;
        try { state = JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(file, ct), JsonSerializerOptions.Web); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        if (state is null) return "Packboat has no backup. If its server breaks, everything here is gone. On the server, run: sudo packboat backup --to <place>";
        if (state.Damaged) return "The last check of the backups of Packboat failed. To see why, run on the server: sudo packboat backup";
        if (state.LastUtc is { } last && last > clock.GetUtcNow().UtcDateTime.AddDays(-1)) return null;
        return (state.LastUtc is null ? "The backup of Packboat has never worked." : $"The last backup of Packboat is from {state.LastUtc:d MMMM yyyy, HH:mm} UTC.") +
            " To see why, run on the server: sudo packboat backup";
    }
}
