using System.Text.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

public sealed class ContainerStateTests
{
    private const string Image = "localhost:5000/app@sha256:1";
    private readonly BerthRun _run = new(new BerthLaunch(Guid.NewGuid(), null, 8080, "/"), Image, "Running", ContainerId: "abc", ContainerName: "packboat-app");

    [Fact]
    public void Running_container_reports_its_loopback_port_and_health()
    {
        var container = Container("running");
        container["State"]!["Health"] = new JsonObject { ["Status"] = "healthy" };
        container["NetworkSettings"]!["Ports"]!["8080/tcp"] = new JsonArray(Binding("127.0.0.1", "49160"), Binding("0.0.0.0", "80"));
        var before = _run with { Status = "Starting", ExitCode = 1, FinishedAt = "earlier", Readiness = "Ready" };
        Check(Read(container, before) == _run with { HostPort = 49160, Health = "healthy" });
    }

    [Fact]
    public void Running_container_without_a_published_port_or_health_check_reports_neither()
    {
        var before = _run with { HostPort = 49160, Health = "healthy" };
        Check(Read(Container("running"), before) == _run);
        var unpublished = Container("running");
        unpublished["NetworkSettings"]!["Ports"]!["8080/tcp"] = null;
        Check(Read(unpublished, before) == _run);
    }

    [Theory]
    [InlineData("Stopping", null, "Stopped")]
    [InlineData("Stopped", null, "Stopped")]
    [InlineData("Stopped", "now", "Stopped")]
    [InlineData("Stopped", "earlier", "Exited")] // It was started outside Packboat and ended again.
    [InlineData("Running", null, "Exited")]
    public void Exited_container_was_stopped_only_when_that_was_requested(string status, string? finishedAt, string expected)
    {
        var container = Container("exited");
        container["State"]!["ExitCode"] = 137;
        container["State"]!["FinishedAt"] = "now";
        var before = _run with { Status = status, FinishedAt = finishedAt, HostPort = 49160, Health = "healthy" };
        Check(Read(container, before) == _run with { Status = expected, ExitCode = 137, FinishedAt = "now" });
    }

    [Theory]
    [InlineData("created", "Created")]
    [InlineData("dead", "Dead")]
    [InlineData("paused", "Paused")]
    [InlineData("restarting", "Restarting")]
    [InlineData("removing", "Removing")]
    [InlineData("something-new", "Unknown")]
    public void Other_states_clear_earlier_observations(string status, string expected)
    {
        var before = _run with { HostPort = 49160, ExitCode = 1, Health = "healthy", Readiness = "Ready", FinishedAt = "earlier" };
        Check(Read(Container(status), before) == _run with { Status = expected });
    }

    [Fact]
    public void Ignores_a_container_with_another_image()
    {
        var container = Container("running");
        container["Config"]!["Image"] = "localhost:5000/app@sha256:2";
        Check(Read(container, _run) is null);
    }

    [Fact]
    public void Container_found_by_name_must_carry_the_label_of_the_launch()
    {
        var lost = _run with { ContainerId = null };
        var container = Container("running");
        Check(Read(container, lost) is null);
        container["Config"]!["Labels"] = new JsonObject { ["io.packboat.launch"] = Guid.NewGuid().ToString("D") };
        Check(Read(container, lost) is null);
        container["Config"]!["Labels"] = new JsonObject { ["io.packboat.launch"] = _run.Launch.Id.ToString("D") };
        Check(Read(container, lost) == _run);
        // Launches from before the label was added have no recorded name either.
        Check(Read(Container("running"), lost with { ContainerName = null }) == _run);
    }

    private static BerthRun? Read(JsonObject container, BerthRun run) => ContainerState.Read(JsonSerializer.SerializeToElement(container), run);

    private static JsonObject Container(string status) => new()
    {
        ["Id"] = "abc", ["Name"] = "/packboat-app",
        ["Config"] = new JsonObject { ["Image"] = Image, ["Labels"] = null },
        ["State"] = new JsonObject { ["Status"] = status },
        ["NetworkSettings"] = new JsonObject { ["Ports"] = new JsonObject() },
    };

    private static JsonObject Binding(string host, string port) => new() { ["HostIp"] = host, ["HostPort"] = port };
}
