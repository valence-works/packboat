using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

/// <summary>The current deployment and launch history of one placement, saved as JSON files in its directory.</summary>
internal sealed class Berth(string directory, Guid org, Guid project, Guid? environment)
{
    public Guid Organization => org;
    private readonly string file = Path.Combine(directory, "berth.json");
    private readonly string historyDirectory = Path.Combine(directory, "berth-history");
    public readonly SemaphoreSlim Gate = new(1, 1);
    public bool Active { get; set; }
    public string Name(BerthLaunch launch) => launch.Source?.Container?.ServiceName is { } name
        ? environment is { } id ? $"packboat-{org:N}-env-{id:N}-svc-{name}-{launch.Id:N}" :
            $"packboat-{org:N}-svc-{name}-{launch.Id:N}" : $"packboat-{org:N}-{project:N}-{launch.Id:N}";
    private string HistoryFile(Guid id) => Path.Combine(historyDirectory, $"{id:N}.json");
    public BerthRun? Read() => File.Exists(file) ? ReadFile(file) : null;

    private static BerthRun ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return PortalJson.Decode<BerthRun>(reader.ReadToEnd());
    }

    public BerthLaunchRecord? FindLaunch(Guid id)
    {
        if (Read() is { } latest && latest.Launch.Id == id) return new(true, latest);
        var path = HistoryFile(id);
        return File.Exists(path) ? new(false, ReadFile(path)) : null;
    }

    public List<BerthLaunchRecord> RecentLaunches()
    {
        const int limit = 20;
        var records = new List<BerthLaunchRecord>(limit);
        var latest = Read();
        if (latest is not null) records.Add(new(true, latest));
        var history = new DirectoryInfo(historyDirectory);
        if (!history.Exists) return records;

        // Existing archive files are written when a later launch takes over. A runner
        // interrupted between archive and handover may still have the same current ID.
        var archives = history.EnumerateFiles("*.json")
            .Where(entry => Guid.TryParseExact(Path.GetFileNameWithoutExtension(entry.Name), "N", out var id) && id != latest?.Launch.Id)
            .OrderByDescending(entry => entry.LastWriteTimeUtc)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .Take(limit - records.Count);
        foreach (var archive in archives) records.Add(new(false, ReadFile(archive.FullName)));
        return records;
    }

    public bool WasSuperseded(Guid id) => File.Exists(HistoryFile(id));
    public void Archive(BerthRun run) => Write(HistoryFile(run.Launch.Id), run);
    public void Save(BerthRun run) => Write(file, run);

    private static void Write(string file, BerthRun run)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, PortalJson.Encode(run));
        File.Move(temporary, file, overwrite: true);
    }
}
