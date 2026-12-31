using System.Text.Json;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

/// <summary>
/// Puts a script named docker first on PATH. It records its arguments and the files it was given,
/// so these tests need no Docker engine. Every test in the process sees that PATH, so nothing else runs meanwhile.
/// </summary>
[Collection(nameof(DockerCliTests))]
[CollectionDefinition(nameof(DockerCliTests), DisableParallelization = true)]
public sealed class DockerCliTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly Dictionary<string, string?> _environment = [];

    public DockerCliTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The docker stand-in is a shell script.");
        Set("PATH", _directory.FullName + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        Set("DOCKER_HOST", "unix:///var/run/docker.sock");
        Set("DOCKER_CONTEXT", null);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _environment) Environment.SetEnvironmentVariable(name, value);
        _directory.Delete(true);
    }

    [Fact]
    public async Task Returns_output_and_reports_failure_with_the_given_message()
    {
        Docker("echo out; echo problem >&2; [ \"$2\" = ok ]");
        Check(await DockerCli.RunAsync(["test", "ok"], Token) is { Success: true, Out: "out\n", Error: "problem\n" });
        Check(await DockerCli.RunAsync(["test", "bad"], Token) is { Success: false });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DockerCli.RequireAsync(["test", "bad"], "Could not test.", Token));
        Check(error.Message == "Could not test.");
    }

    [Theory]
    [InlineData(1, 0, true, 1)]
    [InlineData(3, 0, true, 3)]
    // Only a Kuma that just started may need more time, so a question that keeps failing ends without an answer.
    [InlineData(3, 60, false, 1)]
    [InlineData(int.MaxValue, 29, false, null)]
    public async Task Asks_Kuma_again_when_it_just_started(int answers, int age, bool success, int? asked)
    {
        var started = DateTime.UtcNow.AddSeconds(-age).ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) + "00Z";
        Docker($"[ \"$1\" = container ] && echo {started} && exit; echo x >> \"$HERE/asked\"; [ $(wc -l < \"$HERE/asked\") -ge {answers} ] && echo rows");
        var answer = await LocalMonitoring.AskNewKumaAsync("kuma", TimeSpan.FromMilliseconds(1), Token);
        Assert.Equal((success, success ? "rows\n" : ""), (answer.Success, answer.Out));
        if (asked is { } times) Assert.Equal(times, File.ReadAllLines(Path.Combine(_directory.FullName, "asked")).Length);
    }

    [Fact]
    public async Task Keeps_only_the_end_of_long_logs()
    {
        Docker("head -c 50000 /dev/zero | tr '\\0' a; printf end");
        var logs = await DockerCli.RunAsync(["container", "logs"], Token);
        Check(logs.Out.Length == 12_000 && logs.Out.EndsWith("aend"));
        var inspect = await DockerCli.RunAsync(["container", "inspect"], Token);
        Check(inspect.Out.Length == 50_003);
    }

    [Fact]
    public async Task Cancellation_stops_the_process()
    {
        Docker("echo $$ > \"$HERE/pid\"; exec sleep 30");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        // Callbacks run newest first. This one holds up any callback that RunAsync registered before it read the input,
        // so the caller resumes first. RunAsync must still stop the process.
        await using var input = new SlowCancellation(stop.Token);
        var run = DockerCli.RunAsync(["container", "start"], stop.Token, input);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var pid = Path.Combine(_directory.FullName, "pid");
        while (!File.Exists(pid) || File.ReadAllText(pid).Length == 0) await Task.Delay(20, deadline.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        while (Running(int.Parse(File.ReadAllText(pid)))) await Task.Delay(20, deadline.Token);
    }

    [Fact]
    public async Task Passes_container_variables_in_a_private_file_and_deletes_it()
    {
        Docker("""
            echo "$@" > "$HERE/args"
            while [ "$1" != --env-file ]; do shift; done
            cp "$2" "$HERE/env"; ls -l "$2" | cut -c1-10 > "$HERE/mode"; echo "$2" > "$HERE/path"
            """);
        await DockerCli.CreateWithEnvironmentAsync(["container", "create"], "app@sha256:1", "net", ["PASSWORD=secret value"], Token);
        Check(!Recorded("args").Contains("secret") && Recorded("args").Contains("--network net"));
        Check(Recorded("env") == "PASSWORD=secret value\n");
        Check(Recorded("mode") == "-rw-------\n");
        Check(!File.Exists(Recorded("path").Trim()));
    }

    [Fact]
    public async Task Pulls_with_the_given_bearer_only()
    {
        Set("DOCKER_AUTH_CONFIG", "ambient");
        Docker("""
            [ "$1" = --config ] || exit 1
            cp "$2/config.json" "$HERE/config"; echo "$2" > "$HERE/path"; echo "[$DOCKER_AUTH_CONFIG]" > "$HERE/ambient"
            """);
        await DockerCli.PullAsync("review.example/app@sha256:1", "review.example", "one-use", Token);
        using var config = JsonDocument.Parse(Recorded("config"));
        Check(config.RootElement.GetProperty("auths").GetProperty("review.example").GetProperty("registrytoken").GetString() == "one-use");
        Check(Recorded("ambient") == "[]\n");
        Check(!Directory.Exists(Recorded("path").Trim()));
    }

    [Theory]
    [InlineData("tcp://10.0.0.5:2375")]
    [InlineData("ssh://build@example.com")]
    public async Task Refuses_a_remote_engine(string host)
    {
        Set("DOCKER_HOST", host);
        Docker("echo linux/amd64");
        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerCli.PlatformAsync(Token));
    }

    [Fact]
    public async Task Reads_the_platform_of_a_local_engine()
    {
        Docker("echo linux/amd64");
        Check(await DockerCli.PlatformAsync(Token) == "linux/amd64");
    }

    /// <summary>An empty stream that delays older cancellation callbacks once it has been read.</summary>
    private sealed class SlowCancellation(CancellationToken stop) : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
        {
            stop.Register(() => Thread.Sleep(500));
            return Task.CompletedTask;
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Recorded(string name) => File.ReadAllText(Path.Combine(_directory.FullName, name));

    private void Docker(string script)
    {
        var path = Path.Combine(_directory.FullName, "docker");
        File.WriteAllText(path, $"#!/bin/sh\nHERE='{_directory.FullName}'\n{script}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private void Set(string name, string? value)
    {
        _environment.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    private static bool Running(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }
}
