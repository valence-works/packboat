using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

internal sealed partial class RegistryPublisher(HttpClient http, ArtifactStore artifacts, IConfiguration configuration,
    PortalDb db, WorkspaceCredentials credentials, CloudConnections cloud, AzureCloudAuthentication azure)
{
    private const string EntraUser = "00000000-0000-0000-0000-000000000000";

    public async Task<RunnerReply> PublishAsync(OperationInput input, CancellationToken ct)
    {
        var execution = input.OperationId.ToString("N");
        await using var saved = await artifacts.OpenAsync(input.OrganizationId, input.ProjectId, input.OperationId, "result.json", ct);
        if (saved is not null)
        {
            var previous = await JsonSerializer.DeserializeAsync<RunnerReply>(saved, PortalJson.Options, ct);
            return previous?.ExecutionId == execution ? previous : throw new InvalidDataException("Unexpected publication identity.");
        }

        var directory = Directory.CreateTempSubdirectory("packboat-publish-");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(12));
            var token = deadline.Token;
            var authFile = Path.Combine(directory.FullName, "auth.json");
            var (registry, repository, account) = await TargetAsync(input, token);
            await RequireSkopeoAsync(["login", "--authfile", authFile, "--username=" + account.Username,
                "--password-stdin", registry], account.Password, token);
            var build = input.ParentId!.Value;
            var tag = $"docker://{repository}:candidate-{build:N}";
            // Replaying the copy keeps the reported digest tied to the verified archive even when the destination tag is mutable.
            var archive = Path.Combine(directory.FullName, "image.tar");
            var digestFile = Path.Combine(directory.FullName, "digest.txt");
            if (artifacts is AzureArtifactStore hosted)
                await hosted.Job(input.OrganizationId, input.ProjectId, build, "verified-image.tar").DownloadToAsync(archive, token);
            else
            {
                await using var verified = await artifacts.OpenAsync(input.OrganizationId, input.ProjectId, build, "verified-image.tar", token)
                    ?? throw new FileNotFoundException("The verified image archive is unavailable.");
                await using var copy = File.Create(archive);
                await verified.CopyToAsync(copy, token);
            }
            await RequireSkopeoAsync(["copy", "--dest-authfile", authFile, "--digestfile", digestFile, "docker-archive:" + archive, tag], null, token);
            var digest = (await File.ReadAllTextAsync(digestFile, token)).Trim();
            if (!DigestPattern().IsMatch(digest)) throw new InvalidDataException("The registry returned an invalid manifest digest.");
            var reply = new RunnerReply(execution, "Succeeded", new OperationResult(Image: repository + "@" + digest, Digest: digest),
                Stage: ExecutionStage.PublishingImage);
            await artifacts.StorePublicationResultAsync(input.OrganizationId, input.ProjectId, input.OperationId, reply, ct);
            return reply;
        }
        finally { directory.Delete(recursive: true); }
    }

    private async Task<(string Host, string Repository, WorkspaceCredentials.Credential Account)> TargetAsync(OperationInput input, CancellationToken ct)
    {
        if (input.Destination is not { } destination)
        {
            var host = configuration["Azure:RegistryHost"];
            if (host is null || !WorkspaceAddresses.IsRegistry(host)) throw new InvalidOperationException("Set Azure:RegistryHost.");
            var tenant = configuration["Azure:TenantId"] ?? throw new InvalidOperationException("Set Azure:TenantId.");
            var identity = AzureArtifactStore.ManagedIdentity(configuration, "Azure:PublisherIdentityClientId");
            var refresh = await ManagedRegistry.ExchangeAsync(http, host, tenant, identity, ct);
            return (host, $"{host}/{InstallationNamespace.Of(configuration)}/builds/{input.OrganizationId:N}/{input.ProjectId:N}", new(EntraUser, refresh));
        }

        if (!WorkspaceAddresses.IsRegistry(destination.Host) || !WorkspaceAddresses.IsRepository(destination.Repository))
            throw new InvalidDataException("The planned registry destination is invalid.");
        var resource = await db.Resources.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == input.OrganizationId &&
            row.Id == destination.RegistryId && row.Kind == ResourceKind.Registry && row.Address == destination.Host, ct);
        WorkspaceCredentials.Credential account;
        if (resource?.Credential is not null)
            account = credentials.Read(resource);
        else if (resource?.CloudConnectionId is { } id && await cloud.FindAsync(db, input.OrganizationId, id, ct) is { } connection &&
            ManagedRegistry.IsRepository(configuration, destination.Repository))
            account = new(EntraUser, await ManagedRegistry.ExchangeAsync(http, destination.Host, connection.AzureScope().TenantId,
                azure.RegistryCredential(connection, write: true), ct));
        else throw new InvalidDataException("The planned registry credentials are unavailable.");
        return (destination.Host, $"{destination.Host}/{destination.Repository}", account);
    }

    private static async Task RequireSkopeoAsync(string[] arguments, string? stdin, CancellationToken ct)
    {
        var info = new ProcessStartInfo("skopeo")
        {
            UseShellExecute = false, RedirectStandardInput = stdin is not null,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start skopeo.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            if (stdin is not null)
            {
                await process.StandardInput.WriteLineAsync(stdin.AsMemory(), ct);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(ct);
            await output;
            await error; // Don't propagate process text that may contain registry connection details.
            if (process.ExitCode != 0) throw new InvalidOperationException($"The private registry {arguments[0]} operation failed.");
        }
        finally
        {
            // A callback on the token can be disposed before it runs, which leaves skopeo running.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception failure) when (failure is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        }
    }

    [GeneratedRegex(@"\Asha256:[a-f0-9]{64}\z")]
    private static partial Regex DigestPattern();
}
