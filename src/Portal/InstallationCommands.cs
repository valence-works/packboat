using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>
/// The packboat command runs the portal's image with one of these, because only the portal knows its database.
/// The image has the settings of the running portal.
/// </summary>
internal static class InstallationCommands
{
    public static async Task<int> RunAsync(string command, TextReader input)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.AddPortalInfrastructure();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var issuer = builder.Configuration["Identity:Authority"]!.TrimEnd('/');
        try { return await ChangeAsync(db, issuer, command, input); }
        catch (InvalidOperationException error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 1;
        }
    }

    private static async Task<int> ChangeAsync(PortalDb db, string issuer, string command, TextReader input)
    {
        switch (command)
        {
            case "require-unused":
                await InstallationData.RequireUnusedAsync(db, CancellationToken.None);
                return 0;
            case "create-organization":
                await InstallationData.CreateOrganizationAsync(db, issuer, PortalJson.Decode<FirstOwner>(await input.ReadToEndAsync()), CancellationToken.None);
                return 0;
            case "end-sessions":
                await InstallationData.EndSessionsAsync(db, PortalJson.Decode<string>(await input.ReadToEndAsync()), DateTime.UtcNow, CancellationToken.None);
                return 0;
            case "move-members":
                await InstallationData.MoveMembersAsync(db, issuer, CancellationToken.None);
                return 0;
            case "organization":
                Console.WriteLine(await InstallationData.OrganizationAsync(db, CancellationToken.None));
                return 0;
            case "list-cloud":
                Console.WriteLine(PortalJson.Encode(await InstallationData.ListCloudAsync(db, CancellationToken.None)));
                return 0;
            case "is-deploying":
                Console.WriteLine(await InstallationData.IsDeployingAsync(db, DateTime.UtcNow, CancellationToken.None) ? "yes" : "no");
                return 0;
            case "copy-database":
                await InstallationData.CopyAsync(db, "/data/database/copy.db", CancellationToken.None);
                return 0;
            case "stop-unfinished-work":
                await InstallationData.StopUnfinishedWorkAsync(db, CancellationToken.None);
                return 0;
            default:
                await Console.Error.WriteLineAsync("Unknown installation command.");
                return 2;
        }
    }
}
