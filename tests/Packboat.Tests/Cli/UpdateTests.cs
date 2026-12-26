using System.Net;
using System.Security.Cryptography;
using Packboat.Cli;
using Packboat.Tests.Support;
using CliInstallation = Packboat.Cli.Installation;
using CliUpdate = Packboat.Cli.Update;

namespace Packboat.Tests.Cli;

public sealed class UpdateTests : IDisposable
{
    private static readonly byte[] Program = [1, 2, 3];
    private readonly string folder = Directory.CreateTempSubdirectory("packboat-update-").FullName;
    private readonly List<string> requests = [];
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task A_command_that_was_checked_is_not_downloaded_again()
    {
        var first = await Download(Program).GetAsync("0.2.0", Stop);
        Assert.Equal(Program, await File.ReadAllBytesAsync(first, Stop));
        requests.Clear();
        Assert.Equal(first, await Download(Program).GetAsync("0.2.0", Stop));
        Assert.Empty(requests);
        // Another release is another download.
        Assert.NotEqual(first, await Download(Program).GetAsync("0.3.0", Stop));
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task A_damaged_command_is_refused_and_not_kept()
    {
        var error = await Assert.ThrowsAsync<CommandException>(() => Download([1, 2]).GetAsync("0.2.0", Stop));
        Assert.Equal("The download is damaged. Run the same command again.", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(folder, "update", "command")));
        Assert.True(File.Exists(await Download(Program).GetAsync("0.2.0", Stop)));
    }

    [Fact]
    public async Task An_update_that_somebody_gave_up_keeps_going_back()
    {
        var update = await InterruptedAsync();
        Assert.True(update.Started);
        update.GiveUp();
        // The new version is still in .env when the server stops right now.
        Assert.False(new CliUpdate(new CliInstallation(folder)).Started);
    }

    [Fact]
    public async Task Only_a_copy_that_is_not_complete_is_removed()
    {
        var update = await InterruptedAsync();
        var copying = Directory.CreateDirectory(Path.Combine(folder, "update", "copying"));
        await File.WriteAllTextAsync(Path.Combine(copying.FullName, "portal.db"), "half", Stop);
        update.RemoveUnfinishedCopy();
        Assert.False(Directory.Exists(copying.FullName));
        Assert.True(new CliInstallation(folder).Updating);
        update.RemoveUnfinishedCopy();
    }

    /// <summary>A server that stopped when the new release had started.</summary>
    private async Task<CliUpdate> InterruptedAsync()
    {
        var installation = new CliInstallation(folder);
        Directory.CreateDirectory(installation.BeforeUpdate);
        await File.WriteAllTextAsync(Path.Combine(installation.BeforeUpdate, ".env"), "PACKBOAT_VERSION=0.1.0\n", Stop);
        await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "PACKBOAT_VERSION=0.2.0\n", Stop);
        return new(new CliInstallation(folder));
    }

    private ReleaseDownload Download(byte[] program) => new(new(new RoutingHandler(request =>
    {
        var path = request.RequestUri!.AbsoluteUri;
        requests.Add(path);
        return new(HttpStatusCode.OK)
        {
            Content = path.EndsWith("/packboat.sha256", StringComparison.Ordinal)
                ? new StringContent(Convert.ToHexStringLower(SHA256.HashData(Program)) + "  packboat\n") : new ByteArrayContent(program)
        };
    })), folder);
}
