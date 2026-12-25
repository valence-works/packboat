using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class WorkbenchProjectionAuthority
{
    internal static string PlacementLabel(Guid org, Guid placement) => $"{QualificationLabel}={org:D}/{placement:D}";

    // Use the same scoped authority and private access files as operator-prepared placements.
    internal static void WriteReleaseGrants(string directory, Guid org, TemplatePlacement placement, string network,
        string host, string container, string database, string password, Dictionary<string, string> settings)
    {
        static byte[] Write(string path, object value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Strict);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(path, options);
            stream.Write(bytes);
            return bytes;
        }

        Access SaveAccess(object value)
        {
            var reference = new ProjectionSecretReference(Guid.NewGuid(), "1");
            var path = FileFor(directory, reference);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new(reference, WorkbenchProjection.Sha256(Write(path, value)));
        }

        Write(Path.Combine(directory, "placement.json"), placement);
        var scope = new Scope(org, placement.EnvironmentId);
        var target = new EngineGrant(scope, placement.Id, placement.Engine, 1, network, true, SaveAccess(settings));
        var login = SaveAccess(new PgLogin("postgres", password));
        foreach (var name in new[] { database, database + "_alternate" })
        {
            var connection = new ProjectionConnection(Guid.NewGuid(), 1, Guid.NewGuid(), 1, login.Reference);
            var store = new Store(scope, connection, host, container, 5432, name, login.Sha256);
            var assignment = new Assignment(scope, placement.Id, WorkbenchProjection.PrimarySlot, Guid.NewGuid(), 1, connection.Id);
            Write(StudioImport.Grant(directory, connection.Id), new Authority(1, [target], [store], [assignment]));
        }
    }
}
