using Packboat.Cli;
using Packboat.Tests.Runner;

namespace Packboat.Tests.Cli;

/// <summary>Uses a script instead of Docker, which writes down what it was asked.</summary>
[Collection(nameof(DockerCliTests))]
public sealed class ResetTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private readonly string? path = Environment.GetEnvironmentVariable("PATH");
    private string Log => Path.Combine(folder.FullName, "log");

    public ResetTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in for Docker is a shell script.");
        Environment.SetEnvironmentVariable("PATH", folder.FullName + Path.PathSeparator + path);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", path);
        folder.Delete(true);
    }

    [Fact]
    public async Task A_reset_ends_the_open_sessions_while_the_account_is_off()
    {
        Docker(":");
        await ResetAsync();
        var steps = await File.ReadAllTextAsync(Log, TestContext.Current.CancellationToken);
        int off = steps.IndexOf("enabled=false", StringComparison.Ordinal), ended = steps.IndexOf("end-sessions", StringComparison.Ordinal), on = steps.IndexOf("enabled=true", StringComparison.Ordinal);
        Assert.True(off >= 0 && off < ended && ended < on, steps);
    }

    [Fact]
    public async Task An_account_stays_off_when_its_open_sessions_could_not_be_ended()
    {
        Docker("case \"$*\" in *end-sessions*) echo 'The disk is full.' >&2; exit 1;; esac");
        var error = await Assert.ThrowsAsync<CommandException>(ResetAsync);
        Assert.Contains("The disk is full.", error.Message);
        Assert.DoesNotContain("enabled=true", await File.ReadAllTextAsync(Log, TestContext.Current.CancellationToken));
    }

    private Task ResetAsync() => new KeycloakAccounts(new(new(folder.FullName, new()))).ResetAsync("account-1", "one-time", TestContext.Current.CancellationToken);

    private void Docker(string script)
    {
        var file = Path.Combine(folder.FullName, "docker");
        File.WriteAllText(file, $"""
            #!/bin/sh
            echo "$*" >> "{Log}"
            {script}
            case "$*" in *"get "*) echo '[]';; esac
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
