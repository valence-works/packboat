using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

public sealed class ApplicationJobTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Guid _org = Guid.NewGuid();
    private readonly LocalBerths _berths;

    public ApplicationJobTests() => _berths = new(new(_root.FullName), "127.0.0.1:5000", new ConfigurationBuilder().Build(),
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
}
