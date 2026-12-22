using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal interface IResourceProvider
{
    string Kind { get; }
    Task ConfigureAsync(BerthRun resource, ResourceBinding? binding, string? password, CancellationToken ct);
}

// Only the approved digest is allowed to receive a provisioning request. Passwords never enter
// command arguments, output, or the portal's application journal.
internal sealed class MongoDatabase : IResourceProvider
{
    public string Kind => DatabaseProviders.Mongo.Id;

    private const string Script = """
        const input = JSON.parse(require("fs").readFileSync(0, "utf8"))
        const admin = db.getSiblingDB("admin")
        admin.auth(process.env.MONGO_INITDB_ROOT_USERNAME, process.env.MONGO_INITDB_ROOT_PASSWORD)
        if (!admin.runCommand({connectionStatus:1}).authInfo.authenticatedUsers.length) quit(2)
        if (input.user) {
          const user = admin.getUser(input.user)
          const role = input.readOnly ? "read" : "readWrite"
          if (user && (user.roles.length !== 1 || user.roles[0].role !== role ||
                       user.roles[0].db !== input.database)) quit(3)
          if (input.password) {
            if (user) quit(4)
            admin.createUser({user:input.user, pwd:input.password, roles:[{role,db:input.database}]})
          } else if (user) {
            admin.dropUser(input.user)
          }
        }
        """;

    public async Task ConfigureAsync(BerthRun resource, ResourceBinding? binding, string? password, CancellationToken ct)
    {
        if (resource is not { Status: "Running", ContainerId: { } container } ||
            !DatabaseProviders.Mongo.Matches(resource.Launch)) throw new InvalidOperationException("The database launch changed.");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { user = binding?.Username, database = binding?.Database,
            readOnly = binding?.GrantId is not null, password });
        try
        {
            // The official image uses a temporary loopback-only process during initialization.
            // Wait for the final process before making a single change to a scoped account.
            for (var attempt = 0; attempt < (binding is null ? 30 : 1); attempt++)
            {
                using var input = new MemoryStream(payload);
                var result = await LocalBerths.DockerAsync(["exec", "-i", container, "mongosh", "--quiet", "--norc",
                    "--host", "127.0.0.1", "--eval",
                    "if (require('fs').readFileSync('/proc/1/comm','utf8').trim() !== 'mongod') quit(5); " + Script], ct, input);
                if (result.Success) return;
                if (binding is null) await Task.Delay(750, ct);
            }
            throw new InvalidOperationException("Database setup failed. Check the resource and its initialization before retrying.");
        }
        finally { Array.Clear(payload); }
    }
}
