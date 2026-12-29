using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;
using Packboat.Tests.Support;

namespace Packboat.Tests.Runner;

public sealed class ApplicationJobTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Guid _org = Guid.NewGuid();
    private readonly LocalBerths _berths;

    public ApplicationJobTests() => _berths = Berths();

    private LocalBerths Berths(params (string, string?)[] settings) => new(new(_root.FullName), "127.0.0.1:5000", Settings.Of(settings),
        new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance), NullLogger<LocalBerths>.Instance, [], null!);

    public void Dispose() => _root.Delete(true);

    // A client that sees the outcome may send its next request before the file system call that wrote it returns.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Next_operation_waits_for_a_job_whose_outcome_is_already_visible(bool fails)
    {
        var ct = TestContext.Current.CancellationToken;
        var app = new ContainerApplication(Guid.NewGuid(), "Shop", []);
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Save(string phase)
        {
            _berths.SaveGroup(_org, app, phase);
            visible.SetResult();
            Thread.Sleep(200);
        }

        _berths.BeginJob(_org, app, "Deploying", async () =>
        {
            await Task.Yield();
            if (fails) throw new InvalidOperationException();
        }, () => Save("Active"), _ => Save("Failed"));
        await visible.Task.WaitAsync(ct);

        Check(await _berths.RemoveGroupAsync(_org, app.Id, true, ct) is { Phase: "Removed" });
    }

    [Fact]
    public void The_runner_checks_itself_whether_a_start_command_is_allowed()
    {
        var digest = "sha256:" + new string('1', 64);
        BerthRequest Request(string? command)
        {
            var image = new OciArtifact("docker-hub", "docker.io", "acme/web", digest, digest, digest, "linux/amd64", "Unknown")
            {
                Container = new("unless-stopped", null, "", "", null, "web") { Command = command }
            };
            return new(new(Guid.NewGuid(), null, 8080, "/", image, "web"), image.Image + "@" + digest, Variables: []);
        }
        var command = StartCommand.Encode(["sh", "-c", "exec web"]);
        Assert.True(Berths().Accepts(_org, Guid.Empty, Request(command)));
        var closed = Berths(("Oci:Commands", "false"));
        Assert.False(closed.Accepts(_org, Guid.Empty, Request(command)));
        Assert.True(closed.Accepts(_org, Guid.Empty, Request(null)));
        // The same without that setting, when an operator chose the images.
        var limited = Berths(("Oci:Sources:docker-hub:OrganizationId", _org.ToString()), ("Oci:Sources:docker-hub:Registry", "docker.io"), ("Oci:Sources:docker-hub:Namespace", "acme"));
        Assert.False(limited.Accepts(_org, Guid.Empty, Request(command)));
        Assert.True(limited.Accepts(_org, Guid.Empty, Request(null)));
    }
}
