using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Nuplane.Portal.Persistence;

internal static class ConnectedSystemUpgrade
{
    public static async Task RunAsync()
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var directory = Directory.CreateTempSubdirectory("packboat-system-upgrade-");
        try
        {
            await using PortalDb db = Create();
            try
            {
                var old = db.Database.GetMigrations().Single(id => id.EndsWith("_InvitationEmail", StringComparison.Ordinal));
                await db.GetService<IMigrator>().MigrateAsync(old);
                var org = Guid.NewGuid();
                var project = Guid.NewGuid();
                var completed = Guid.NewGuid();
                var input = PortalJson.Encode(new DeploymentInput(project, Guid.NewGuid(), Guid.NewGuid(), "registry/image@digest", "digest"));
                var result = PortalJson.Encode(new DeploymentResult("existing-revision", "registry/image@digest"));
                db.Organizations.Add(new() { Id = org, Name = "Existing", Slug = "existing" });
                await db.SaveChangesAsync();
                // Populate the historical schema before migrating it to the current project model.
                var settings = "{}";
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO Projects (OrganizationId, Id, Name, BaseImage, ShellSettings, Revision) VALUES ({org}, {project}, 'Existing project', 'existing', {settings}, 0)");
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO CloudOperations (OrganizationId, Id, ConnectionId, ScopeHash, Kind, Status, Target, Actor, Input, Result, RequestedUtc, CompletedUtc) VALUES ({org}, {completed}, {Guid.NewGuid()}, 'existing', {(int)CloudOperationKind.Deployment}, {(int)CloudOperationStatus.Succeeded}, 'existing', 'existing', {input}, {result}, {DateTime.UtcNow}, {DateTime.UtcNow})");
                db.ChangeTracker.Clear();
                var previous = db.Database.GetMigrations().Single(id => id.EndsWith("_ConnectedSystem", StringComparison.Ordinal));
                await db.GetService<IMigrator>().MigrateAsync(previous);
                if (await db.LogicalServices.AnyAsync()) throw new InvalidDataException("Upgrade inferred an undeclared service.");
                var environment = Guid.NewGuid(); var service = Guid.NewGuid(); var placement = Guid.NewGuid(); var now = DateTime.UtcNow;
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO LogicalServices (OrganizationId, Id, Name, NameKey, Revision, UpdatedUtc) VALUES ({org}, {service}, 'Portal', 'PORTAL', 2, {now})");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ServiceEnvironments (OrganizationId, Id, Name, NameKey, Revision, UpdatedUtc) VALUES ({org}, {environment}, 'Staging', 'STAGING', 1, {now})");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ServicePlacements (OrganizationId, Id, ServiceId, EnvironmentId, ProjectId, HostedDeploymentId, Revision, UpdatedUtc, Detached) VALUES ({org}, {placement}, {service}, {environment}, {project}, {completed}, 3, {now}, 0)");
                var monitoringSchema = db.Database.GetMigrations().Single(id => id.EndsWith("_ConnectedMonitoring", StringComparison.Ordinal));
                await db.GetService<IMigrator>().MigrateAsync(monitoringSchema);
                var approved = Guid.NewGuid();
                var owner = Guid.NewGuid();
                var legacyPlan = new {
                    Version = 1, Organization = org, Environment = environment, EnvironmentRevision = 1, Application = placement,
                    ApplicationName = "Portal", EnvironmentName = "Staging", PlacementRevision = 3, ServiceRevision = 2,
                    Project = project, ProjectRevision = 0, Target = new ExecutionTarget("LocalDocker", "legacy-target", "linux/amd64"),
                    Endpoint = new ReviewedEndpoint(project, Guid.NewGuid(), "original-container", "original-digest", 80, "/"),
                    Template = MonitoringContract.Release("linux/amd64", MonitoringContract.HistoryId, "1.0.0"), Monitor = Guid.NewGuid(), Retention = "Retain history",
                    Actions = MonitoringContract.Actions(), SecretReferences = Array.Empty<MonitoringSecretReference>()
                };
                var planBytes = PortalJson.Encode(legacyPlan);
                var fingerprint = MonitoringContract.Fingerprint(legacyPlan);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MonitoringExecutions (OrganizationId, Id, EnvironmentId, ApplicationId, RequestedBy, [Plan], Fingerprint, Status, ReviewedUtc, ApprovedUtc, Revision) VALUES ({org}, {approved}, {environment}, {placement}, {owner}, {planBytes}, {fingerprint}, 'Succeeded', {now}, {now}, 7)");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MonitoringStep (OrganizationId, ExecutionId, ActionId, State, ProviderId, CompletedUtc, Attempts) VALUES ({org}, {approved}, 'history', 'Succeeded', 'original-history', {now}, 1)");
                var relaySchema = db.Database.GetMigrations().Single(id => id.EndsWith("_MonitoringRelayReconnection", StringComparison.Ordinal));
                await db.GetService<IMigrator>().MigrateAsync(relaySchema);
                var installed = Guid.NewGuid();
                var v2 = PortalJson.Decode<MonitoringPlan>(planBytes) with { Version = 2, ReconnectionPolicy = MonitoringContract.SameInstanceReconnect };
                var installedPlan = PortalJson.Encode(v2);
                var installedFingerprint = MonitoringContract.Fingerprint(v2);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MonitoringExecutions (OrganizationId, Id, EnvironmentId, ApplicationId, RequestedBy, [Plan], Fingerprint, Status, ReviewedUtc, ApprovedUtc, Revision, ConnectionState, NextConnectionCheckUtc) VALUES ({org}, {installed}, {environment}, {placement}, {owner}, {installedPlan}, {installedFingerprint}, 'Succeeded', {now}, {now}, 11, 'Bound', {now})");
                await db.Database.MigrateAsync();
                var existing = await db.MonitoringExecutions.SingleAsync(e => e.Id == installed);
                if (existing.ApprovedOwnerGeneration != null || existing.ReapprovedUtc != null || existing.Status != "Succeeded" ||
                    existing.Plan != installedPlan || existing.Fingerprint != installedFingerprint || existing.Revision != 11)
                    throw new InvalidDataException("A legacy v2 installation changed or received inferred approval.");
                var historical = await db.MonitoringExecutions.Include(e => e.Steps).SingleAsync(e => e.Id == approved);
                if (historical.Id != approved || historical.Fingerprint != fingerprint || historical.Plan != planBytes ||
                    MonitoringContract.Fingerprint(PortalJson.Decode<MonitoringPlan>(historical.Plan)) != fingerprint ||
                    historical.Revision != 7 || historical.ApprovedOwnerGeneration != null || historical.ReapprovedUtc != null || historical.NextConnectionCheckUtc != null || historical.ConnectionState != null ||
                    historical.Steps.Single().ProviderId != "original-history" || await db.Set<RelayReconnection>().AnyAsync())
                    throw new InvalidDataException("A version 1 approval or its existing receipt changed during upgrade.");
                var receipt = await db.CloudOperations.AsNoTracking().SingleAsync();
                if (receipt.Id != completed || receipt.OrganizationId != org || receipt.Input != input || receipt.Result != result ||
                    receipt.Status != CloudOperationStatus.Succeeded || !await db.Projects.AnyAsync(row => row.OrganizationId == org && row.Id == project && row.ProfilePlanId == null) ||
                    await db.HostedResourceRegistrations.AnyAsync() || await db.ApplicationVersions.AnyAsync() ||
                    !await db.ServiceEnvironments.AnyAsync(e => e.Id == environment && e.ExecutionTargetId == null) ||
                    !await db.ServicePlacements.AnyAsync(p => p.Id == placement && p.Revision == 3 && p.ProjectId == project && p.HostedDeploymentId == completed && p.LocalLaunchId == null && p.MonitoringExecutionId == null))
                    throw new InvalidDataException("A legacy record changed or an unconfigured identity appeared during upgrade.");
                Console.WriteLine("Populated database upgrade preserved the project, deployment receipt and existing placement and version 1 monitoring receipt without inferring a target or reconnection approval.");
            }
            finally { await db.Database.EnsureDeletedAsync(); }
        }
        finally { directory.Delete(recursive: true); }

        PortalDb Create()
        {
            if (config["Portal:Database"] == "Sqlite")
                return new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={Path.Combine(directory.FullName, "upgrade.db")}").Options);
            if (config["Portal:Database"] != "SqlServer") throw new InvalidOperationException("Select the integration database provider.");
            var server = new SqlConnectionStringBuilder(config.GetConnectionString("Portal"));
            var host = server.DataSource.Split(',')[0];
            if (!IPAddress.TryParse(host, out var address) || !IPAddress.IsLoopback(address))
                throw new InvalidOperationException("Use a loopback SQL Server fixture.");
            server.InitialCatalog = "PackboatUpgrade_" + Guid.NewGuid().ToString("N");
            return new SqlServerPortalDb(new DbContextOptionsBuilder<SqlServerPortalDb>().UseSqlServer(server.ConnectionString).Options);
        }
    }
}
