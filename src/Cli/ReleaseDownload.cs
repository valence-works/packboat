using System.Security.Cryptography;

namespace Packboat.Cli;

/// <summary>
/// Downloads the command of another release. It stays until that release is installed, so an update that was interrupted can also be
/// finished without GitHub.
/// </summary>
internal sealed class ReleaseDownload(HttpClient http, string folder)
{
    private const string Releases = "https://github.com/valence-works/packboat/releases";
    private const UnixFileMode OnlyRoot = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly string commands = Path.Combine(folder, "update", "command");

    /// <returns>The program, which has the right checksum.</returns>
    public async Task<string> GetAsync(string version, CancellationToken ct)
    {
        var ready = Path.Combine(commands, version);
        if (Directory.Exists(ready)) return Path.Combine(ready, "packboat");
        Console.WriteLine($"Downloading Packboat {version}");
        // Somebody else can be doing the same, so it only gets its own name after the check.
        var own = Directory.CreateDirectory(Path.Combine(commands, Guid.NewGuid().ToString("N")), OnlyRoot).FullName;
        try
        {
            var target = Path.Combine(own, "packboat");
            var expected = (await http.GetStringAsync($"{Releases}/download/v{version}/packboat.sha256", ct)).Split(' ')[0];
            await using (var file = File.Create(target))
            {
                await using var download = await http.GetStreamAsync($"{Releases}/download/v{version}/packboat", ct);
                await download.CopyToAsync(file, ct);
                // Its name says that it is good, also after a power cut.
                file.Flush(flushToDisk: true);
            }
            await using (var written = File.OpenRead(target))
                if (!Convert.ToHexStringLower(await SHA256.HashDataAsync(written, ct)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new CommandException("The download is damaged. Run the same command again.");
            File.SetUnixFileMode(target, OnlyRoot);
            if (!Directory.Exists(ready)) Directory.Move(own, ready);
            return Path.Combine(ready, "packboat");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new CommandException($"The download stopped: {error.Message}");
        }
        finally { if (Directory.Exists(own)) Directory.Delete(own, recursive: true); }
    }

    /// <summary>Removes every command that was downloaded. One that still runs isn't harmed by that.</summary>
    public void Clear()
    {
        if (Directory.Exists(commands)) Directory.Delete(commands, recursive: true);
    }
}
