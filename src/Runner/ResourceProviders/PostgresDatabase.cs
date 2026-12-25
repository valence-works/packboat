using System.Text;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// Only the runner provisions accounts. The catalog cannot supply SQL, an executable or a mount.
internal sealed class PostgresDatabase : IResourceProvider
{
    public string Kind => DatabaseProviders.Postgres.Id;
    private const string Connect = """
        test "$(cat /proc/1/comm)" = postgres
        export PGPASSWORD="$POSTGRES_PASSWORD"
        exec psql -X -w -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -U "$POSTGRES_USER" -d postgres
        """;

    public async Task ConfigureAsync(BerthRun resource, ResourceBinding? binding, string? password, CancellationToken ct)
    {
        if (resource is not { Status: "Running", ContainerId: { } container } ||
            !DatabaseProviders.Postgres.Matches(resource.Launch)) throw new InvalidOperationException("The database launch changed.");
        var payload = Encoding.UTF8.GetBytes(binding is null
            ? "REVOKE CONNECT ON DATABASE postgres, template1, administrator FROM PUBLIC;\n"
            : Script(binding, password));
        try
        {
            // The upstream entrypoint runs a temporary init server before it execs postgres.
            for (var attempt = 0; attempt < (binding is null ? 40 : 1); attempt++)
            {
                using var input = new MemoryStream(payload);
                var result = await LocalBerths.DockerAsync(["exec", "-i", container, "sh", "-ec", Connect], ct, input);
                if (result.Success) return;
                if (binding is null) await Task.Delay(750, ct);
            }
            throw new InvalidOperationException("PostgreSQL setup failed. Check the server and its retained volume.");
        }
        finally { Array.Clear(payload); }
    }

    private static string Script(ResourceBinding binding, string? password)
    {
        // Use only canonical, runner-generated identifiers. No user-authored SQL or psql input.
        if (binding.Credential == Guid.Empty || !binding.ValidInput() ||
            !Regex.IsMatch(binding.Database, @"\A[a-z][a-z0-9_]{0,23}_[a-f0-9]{32}\z") ||
            password is not null && !Regex.IsMatch(password, @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidOperationException("Invalid PostgreSQL binding.");
        var db = binding.Database;
        var user = binding.Username;
        if (password is null)
            return $"""
                SELECT 'ALTER ROLE "{user}" NOLOGIN' WHERE EXISTS (SELECT FROM pg_roles WHERE rolname='{user}') \gexec
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = '{user}';
                DROP ROLE IF EXISTS "{user}";

                """;

        // Allocation roles outlive logins. A rotation keeps ownership, existing rows and reader grants.
        var writer = "w_" + db;
        var reader = "r_" + db;
        var role = binding.GrantId is null ? writer : reader;
        var create = binding.GrantId is not null ? "" : $"""
            SELECT 'CREATE ROLE "{writer}" NOLOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname='{writer}') \gexec
            SELECT 'CREATE ROLE "{reader}" NOLOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname='{reader}') \gexec
            SELECT 'CREATE DATABASE "{db}"' WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname='{db}') \gexec
            REVOKE ALL ON DATABASE "{db}" FROM PUBLIC;
            GRANT CONNECT ON DATABASE "{db}" TO "{writer}", "{reader}";
            \connect {db}
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE, CREATE ON SCHEMA public TO "{writer}";
            GRANT USAGE ON SCHEMA public TO "{reader}";
            ALTER DEFAULT PRIVILEGES FOR ROLE "{writer}" IN SCHEMA public GRANT SELECT ON TABLES TO "{reader}";

            """;
        // psql hashes the new credential before sending it to the server. Consume it only via stdin.
        return create + $"""
            BEGIN;
            CREATE ROLE "{user}" LOGIN;
            GRANT "{role}" TO "{user}";
            ALTER ROLE "{user}" IN DATABASE "{db}" SET role TO '{role}';
            \password {user}
            {password}
            {password}
            COMMIT;

            """;
    }
}
