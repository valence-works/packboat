using System.Formats.Tar;
using System.Globalization;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class WorkbenchSqlitePreparation
{
    internal const string ToolSha256 = "sha256:ff81e7e23592061ceef307fd59eeb21591248bea84f3450bb1701eb4c02a773e";
    private const string FileName = "elsa.db";
    private const string Destination = "/app/" + FileName;
    private const int User = 1654;
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static byte[] Read(string directory, ProjectionAuxiliarySqlite preparation)
    {
        var path = Path.Combine(directory, "sqlite", preparation.Id.ToString("N"),
            preparation.Revision.ToString(CultureInfo.InvariantCulture) + ".db");
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || file.Length is < 100 or > 16 * 1024 * 1024 ||
            !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != PrivateMode ||
            File.Exists(path + "-wal") || File.Exists(path + "-shm") || File.Exists(path + "-journal"))
            throw new InvalidDataException("The prepared Workbench SQLite file is unavailable or open.");

        var bytes = File.ReadAllBytes(path);
        // Rollback journal format permits a standalone, closed database file to be handed off.
        if (bytes.Length < 100 || !bytes.AsSpan().StartsWith("SQLite format 3\0"u8) || bytes[18] != 1 || bytes[19] != 1 ||
            WorkbenchProjection.Sha256(bytes) != preparation.Sha256)
            throw new InvalidDataException("The prepared Workbench SQLite file does not match the reviewed revision.");
        return bytes;
    }

    internal static async Task<AuxiliarySqliteReceipt> SeedAsync(string container, byte[] bytes, ProjectionAuxiliarySqlite preparation, CancellationToken ct)
    {
        await RequireFreshAsync(container, ct);
        foreach (var name in new[] { Destination, Destination + "-wal", Destination + "-shm", Destination + "-journal" })
        {
            var existing = await LocalBerths.DockerAsync(["cp", container + ":" + name, "-"], ct, output: Stream.Null);
            if (existing.Success || !existing.Error.Contains("Could not find the file " + name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The new Workbench container has an existing or unverifiable SQLite destination.");
        }

        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Ustar, leaveOpen: true))
        using (var database = new MemoryStream(bytes, writable: false))
        {
            await writer.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, FileName)
            {
                DataStream = database, Uid = User, Gid = User, Mode = PrivateMode
            }, ct);
        }

        tar.Position = 0;
        var copied = await LocalBerths.DockerAsync(["cp", "--archive", "-", container + ":/app"], ct, input: tar);
        if (!copied.Success) throw new InvalidOperationException("Could not install the reviewed Workbench SQLite file.");

        using var returned = new MemoryStream();
        var observed = await LocalBerths.DockerAsync(["cp", container + ":" + Destination, "-"], ct, output: returned);
        if (!observed.Success) throw new InvalidOperationException("Could not read back the prepared Workbench SQLite file.");
        returned.Position = 0;
        using var reader = new TarReader(returned);
        var entry = await reader.GetNextEntryAsync(cancellationToken: ct);
        if (entry is not { Name: FileName, EntryType: TarEntryType.RegularFile, Uid: User, Gid: User, Mode: PrivateMode, DataStream: { } file })
            throw new InvalidOperationException("The prepared Workbench SQLite file ownership or destination changed.");
        using var actual = new MemoryStream();
        await file.CopyToAsync(actual, ct);
        if (WorkbenchProjection.Sha256(actual.ToArray()) != preparation.Sha256)
            throw new InvalidOperationException("The prepared Workbench SQLite file did not match after copy.");
        await RequireFreshAsync(container, ct);
        return new(preparation, Destination, entry.Uid, entry.Gid, DateTimeOffset.UtcNow);
    }

    private static async Task RequireFreshAsync(string container, CancellationToken ct)
    {
        var state = await LocalBerths.RequireAsync(["container", "inspect", "--format", "{{.State.Status}} {{.State.StartedAt}} {{.RestartCount}}", container],
            "Could not verify the new Workbench container.", ct);
        if (state.Out.Trim() != "created 0001-01-01T00:00:00Z 0")
            throw new InvalidOperationException("Workbench SQLite preparation requires a fresh, never-started container.");
    }
}
