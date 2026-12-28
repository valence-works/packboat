using Microsoft.Extensions.Logging.Console;
using Nuplane.Portal.Api;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal;

/// <summary>
/// The packboat command runs the portal's image with one of these, because only the portal knows its database.
/// The image has the settings of the running portal. What needs the address of the provider is only for the Keycloak of that command,
/// because the tokens of another provider can name it differently.
/// </summary>
internal static class InstallationCommands
{
    public static async Task<int> RunAsync(string command, TextReader input)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        // The packboat command reads the answer from the normal output, so a warning must not end up in it.
        builder.Services.Configure<ConsoleLoggerOptions>(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.AddPortalInfrastructure();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        try { return await ChangeAsync(db, builder.Configuration.Authority(), command, input, Console.Out); }
        catch (InvalidOperationException error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            return 1;
        }
    }

    internal static async Task<int> ChangeAsync(PortalDb db, string? authority, string command, TextReader input, TextWriter output)
    {
        switch (command)
        {
            case "require-unused":
                await InstallationData.RequireUnusedAsync(db, CancellationToken.None);
                return 0;
            case "create-organization":
                await InstallationData.CreateOrganizationAsync(db, authority, PortalJson.Decode<NewOrganization>(await input.ReadToEndAsync()), CancellationToken.None);
                return 0;
            case "invite-owner":
                await output.WriteLineAsync(await OnboardingEndpoints.InviteOwnerAsync(db, await InstallationData.OrganizationAsync(db, CancellationToken.None),
                    PortalJson.Decode<string>(await input.ReadToEndAsync()), DateTime.UtcNow, CancellationToken.None));
                return 0;
            case "end-sessions":
                await InstallationData.EndSessionsAsync(db, PortalJson.Decode<string>(await input.ReadToEndAsync()), DateTime.UtcNow, CancellationToken.None);
                return 0;
            case "move-members":
                await InstallationData.MoveMembersAsync(db, authority ?? throw new InvalidOperationException("Set Identity:Authority."), CancellationToken.None);
                return 0;
            case "organization":
                await output.WriteLineAsync((await InstallationData.OrganizationAsync(db, CancellationToken.None)).ToString());
                return 0;
            case "list-cloud":
                await output.WriteLineAsync(PortalJson.Encode(await InstallationData.ListCloudAsync(db, CancellationToken.None)));
                return 0;
            case "is-deploying":
                await output.WriteLineAsync(await InstallationData.IsDeployingAsync(db, DateTime.UtcNow, CancellationToken.None) ? "yes" : "no");
                return 0;
            case "create-key":
                // Whoever controls the server controls Packboat, so a key from here can do everything unless it asks for less.
                var asked = PortalJson.Decode<NewKey>(await input.ReadToEndAsync());
                if (asked is { Permissions: not { Length: > 0 } } and not { Projects: null, Environments: null })
                    throw new InvalidOperationException("Choose with --permission what a limited key may do, such as applications:deploy.");
                var (created, refusal) = await Keys.CreateAsync(db, await InstallationData.OrganizationAsync(db, CancellationToken.None),
                    asked.Permissions is { Length: > 0 } ? asked : asked with { Permissions = Permission.All }, Permission.All, "the server", DateTime.UtcNow, CancellationToken.None);
                if (created is null) throw new InvalidOperationException(refusal!.Message);
                await output.WriteLineAsync(PortalJson.Encode(created));
                return 0;
            case "list-keys":
                await output.WriteLineAsync(PortalJson.Encode(await Keys.ListAsync(db, await InstallationData.OrganizationAsync(db, CancellationToken.None), CancellationToken.None)));
                return 0;
            case "revoke-key":
                var name = PortalJson.Decode<string>(await input.ReadToEndAsync());
                if (!await Keys.RevokeAsync(db, await InstallationData.OrganizationAsync(db, CancellationToken.None), name, DateTime.UtcNow, CancellationToken.None))
                    throw new InvalidOperationException($"There is no key {name}.");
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
