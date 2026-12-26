using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Packboat.Cli;

namespace Packboat.Tests.Cli;

public sealed class ShellTests
{
    [Fact]
    public async Task Stopping_a_command_also_stops_the_program_it_started()
    {
        // This program doesn't read its input, so the command is still writing when it is stopped.
        var seconds = $"30.{Random.Shared.Next(100_000, 999_999)}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Shell.ReadAsync("sleep", [seconds], input: new('x', 1_000_000), ct: stop.Token));

        Assert.DoesNotContain(Process.GetProcessesByName("sleep"), process => Arguments(process.Id).Contains(seconds));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Shell.ReadAsync("sleep", ["30"], ct: stop.Token));
    }

    [Fact]
    public async Task Ctrl_C_in_the_terminal_only_reaches_programs_that_may_be_stopped()
    {
        // A terminal only sends it to programs of its own session.
        async Task<string> SessionAsync(CancellationToken ct) => (await Shell.ReadAsync("sh", ["-c", "cut -d ' ' -f 6 /proc/$$/stat"], ct: ct)).Trim();
        var own = (await File.ReadAllTextAsync("/proc/self/stat", TestContext.Current.CancellationToken)).Split(") ")[1].Split(' ')[3];
        using var stop = new CancellationTokenSource();
        Assert.Equal(own, await SessionAsync(stop.Token));
        Assert.NotEqual(own, await SessionAsync(CancellationToken.None));
    }

    private static string Arguments(int process)
    {
        try { return File.ReadAllText($"/proc/{process}/cmdline"); }
        catch (IOException) { return ""; } // It ended meanwhile.
    }

    [Fact]
    public async Task Docker_is_always_the_one_on_this_server() =>
        Assert.Equal("unix:///var/run/docker.sock,", (await Shell.ReadAsync("sh", ["-c", "echo $DOCKER_HOST,$DOCKER_CONTEXT"], ct: TestContext.Current.CancellationToken)).Trim());

    [Fact]
    public async Task A_port_is_free_when_another_address_of_the_server_uses_it()
    {
        using var other = new TcpListener(IPAddress.Parse("127.0.0.2"), 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;

        Assert.Empty((await Machine.InspectAsync("/", [new(IPAddress.Loopback, port)], TestContext.Current.CancellationToken)).TakenPorts);
        Assert.Equal([port], (await Machine.InspectAsync("/", [new(IPAddress.Any, port)], TestContext.Current.CancellationToken)).TakenPorts);
    }
}
