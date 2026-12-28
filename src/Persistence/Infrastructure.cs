using Azure.Core;
using Azure.Storage.Blobs;
using JasperFx.CodeGeneration.Model;
using JasperFx.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Sqlite;
using Wolverine.SqlServer;

namespace Nuplane.Portal.Persistence;

public static class Infrastructure
{
    public static void AddPortalInfrastructure(this IHostApplicationBuilder host, System.Reflection.Assembly? workerHandlers = null)
    {
        var config = host.Configuration;
        InstallationNamespace.Of(config); // Stops an installation with a mistyped name before it stores anything under it.
        var connection = config.GetConnectionString("Portal")
            ?? throw new InvalidOperationException("Set ConnectionStrings:Portal.");
        var provider = config["Portal:Database"] ?? "Sqlite";
        if (provider == "Sqlite")
        {
            host.Services.AddDbContext<SqlitePortalDb>(x => x.UseSqlite(connection), optionsLifetime: ServiceLifetime.Singleton);
            host.Services.AddScoped<PortalDb>(sp => sp.GetRequiredService<SqlitePortalDb>());
        }
        else if (provider == "SqlServer")
        {
            host.Services.AddDbContext<SqlServerPortalDb>(x => x.UseSqlServer(connection), optionsLifetime: ServiceLifetime.Singleton);
            host.Services.AddScoped<PortalDb>(sp => sp.GetRequiredService<SqlServerPortalDb>());
        }
        else throw new InvalidOperationException("Portal:Database must be Sqlite or SqlServer.");
        host.Services.AddSingleton<WorkspaceCredentials>();
        host.Services.AddSingleton<CloudConnections>();
        host.Services.AddSingleton<CloudConnectionDefinition, AzureCloudConnectionDefinition>();
        host.Services.AddSingleton<AzureCloudAuthentication>();
        host.Services.AddSingleton<PlanFeedGrants>();

        if (config["Azure:BlobServiceEndpoint"] is { Length: > 0 } blobEndpoint)
        {
            if (!Uri.TryCreate(blobEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
                endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
                throw new InvalidOperationException("Set Azure:BlobServiceEndpoint to an HTTPS Blob service endpoint.");
            var credential = AzureArtifactStore.ManagedIdentity(config);
            host.Services.AddSingleton<TokenCredential>(credential);
            host.Services.AddSingleton(new AzureArtifactStore(new BlobServiceClient(endpoint, credential)));
            host.Services.AddSingleton<ArtifactStore>(sp => sp.GetRequiredService<AzureArtifactStore>());
        }
        else
        {
            var paths = new ArtifactPaths(config["Portal:Artifacts"]
                ?? throw new InvalidOperationException("Set Portal:Artifacts."));
            host.Services.AddSingleton(paths);
            host.Services.AddSingleton<ArtifactStore>(new FileArtifactStore(paths));
        }

        host.UseWolverine(options =>
        {
            if (workerHandlers is not null)
            {
                options.Discovery.IncludeAssembly(workerHandlers);
                // The runner client is a typed HttpClient created by IHttpClientFactory.
                options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;
            }
            const string queue = "portal-builds";
            if (provider == "Sqlite")
            {
                options.UseSqlitePersistenceAndTransport(connection).AutoProvision();
                if (workerHandlers is not null) options.ListenToSqliteQueue(queue).UseDurableInbox();
                else options.PublishMessage<DispatchOperation>().ToSqliteQueue(queue).UseDurableOutbox();
            }
            else
            {
                options.UseSqlServerPersistenceAndTransport(connection).AutoProvision();
                if (workerHandlers is not null) options.ListenToSqlServerQueue(queue).UseDurableInbox();
                else options.PublishMessage<DispatchOperation>().ToSqlServerQueue(queue).UseDurableOutbox();
            }
            options.UseEntityFrameworkCoreTransactions();
            if (host.Environment.IsDevelopment())
            {
                options.Durability.NodeReassignmentPollingTime = TimeSpan.FromSeconds(2);
                options.Durability.HealthCheckPollingTime = TimeSpan.FromSeconds(2);
                options.Durability.StaleNodeTimeout = TimeSpan.FromSeconds(10);
            }
        });
        host.Services.AddResourceSetupOnStartup();
    }

    public static async Task InitializePortalDatabaseAsync(this IHost host, string issuer, bool seed)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        await MigrateAsync(db, CancellationToken.None);
        if (seed) await Seed.InitializeAsync(db, issuer);
        // A new version of Packboat can change what a role allows.
        foreach (var organization in await db.Organizations.Select(row => row.Id).ToListAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await Rights.LockAsync(db, organization, CancellationToken.None);
            await Rights.RefreshAsync(db, organization, CancellationToken.None);
            await tx.CommitAsync();
        }
    }

    public static async Task MigrateAsync(PortalDb db, CancellationToken ct)
    {
        // A portal that was killed while it changed a SQLite database leaves this lock behind, and Entity Framework waits for it forever.
        // A SQLite database has one portal, and that is this one, so nobody holds the lock now.
        if (db.Database.IsSqlite() && await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE name = '__EFMigrationsLock'").SingleAsync(ct) > 0)
            await db.Database.ExecuteSqlAsync($"DELETE FROM __EFMigrationsLock", ct);
        await db.Database.MigrateAsync(ct);
    }
}
