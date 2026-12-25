using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

public sealed class BerthTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly Guid _org = Guid.NewGuid();
    private readonly Guid _project = Guid.NewGuid();
    private readonly Berth _berth;

    public BerthTests() => _berth = Open();

    public void Dispose() => _directory.Delete(true);

    [Fact]
    public void Starts_empty()
    {
        Check(_berth.Read() is null);
        Check(_berth.RecentLaunches().Count == 0);
        Check(_berth.FindLaunch(Guid.NewGuid()) is null);
    }

    [Fact]
    public void Saved_run_survives_a_restart()
    {
        var run = Run();
        _berth.Save(run with { Status = "Pulling" });
        _berth.Save(run);
        Check(Open().Read() == run);
        Check(Open().FindLaunch(run.Launch.Id) is { IsLatest: true } found && found.Run == run);
        Check(_directory.GetFiles("*.tmp", SearchOption.AllDirectories).Length == 0);
    }

    [Fact]
    public void Replaced_launch_stays_in_history_and_cannot_be_reused()
    {
        var (first, second) = (Run(), Run());
        _berth.Save(first);
        Check(!_berth.WasSuperseded(first.Launch.Id));
        _berth.Archive(first);
        _berth.Save(second);
        Check(_berth.WasSuperseded(first.Launch.Id) && !_berth.WasSuperseded(second.Launch.Id));
        Check(_berth.FindLaunch(first.Launch.Id) is { IsLatest: false } found && found.Run == first);
    }

    [Fact]
    public void Lists_the_current_launch_first_and_then_the_19_newest()
    {
        var archived = Enumerable.Range(0, 25).Select(_ => Run()).ToArray();
        for (var i = 0; i < archived.Length; i++)
        {
            _berth.Archive(archived[i]);
            File.SetLastWriteTimeUtc(HistoryFile(archived[i]), DateTime.UnixEpoch.AddDays(i));
        }
        var current = Run();
        _berth.Save(current);
        var expected = archived.Reverse().Take(19).Select(r => r.Launch.Id).Prepend(current.Launch.Id);
        Check(_berth.RecentLaunches().Select(r => r.Run.Launch.Id).SequenceEqual(expected));
    }

    [Fact]
    public void Lists_a_launch_once_when_the_runner_stopped_between_archive_and_handover()
    {
        var run = Run();
        _berth.Save(run);
        _berth.Archive(run);
        Check(_berth.RecentLaunches() is [{ IsLatest: true }]);
    }

    [Fact]
    public void Ignores_other_files_in_the_history_folder()
    {
        _berth.Archive(Run());
        File.WriteAllText(Path.Combine(_directory.FullName, "berth-history", "notes.json"), "not a launch");
        Check(_berth.RecentLaunches().Count == 1);
    }

    [Fact]
    public void Container_names_separate_projects_services_and_environments()
    {
        var environment = Guid.NewGuid();
        var build = Run().Launch;
        var service = build with { Source = Service("api") };
        Check(_berth.Name(build) == $"packboat-{_org:N}-{_project:N}-{build.Id:N}");
        Check(_berth.Name(service) == $"packboat-{_org:N}-svc-api-{build.Id:N}");
        Check(Open(environment).Name(service) == $"packboat-{_org:N}-env-{environment:N}-svc-api-{build.Id:N}");
    }

    private Berth Open(Guid? environment = null) => new(_directory.FullName, _org, _project, environment);

    private string HistoryFile(BerthRun run) => Path.Combine(_directory.FullName, "berth-history", $"{run.Launch.Id:N}.json");

    private static BerthRun Run() => new(new BerthLaunch(Guid.NewGuid(), null, 8080, "/"), "localhost:5000/app@sha256:1", "Running");

    private static OciArtifact Service(string name) =>
        new("docker-hub", "docker.io", "team/app", "latest", "sha256:1", "sha256:2", "linux/amd64", "Unknown")
        {
            Container = new("no", null, "", "", null, name)
        };
}
