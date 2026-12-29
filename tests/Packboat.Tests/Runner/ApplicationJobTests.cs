using Microsoft.AspNetCore.DataProtection;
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

    private LocalBerths Berths(params (string, string?)[] settings) => Berths(null!, settings);

    private LocalBerths Berths(IEnvironmentSecretStore secrets, params (string, string?)[] settings) => new(new(_root.FullName), "127.0.0.1:5000", Settings.Of(settings),
        new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance), NullLogger<LocalBerths>.Instance, [], secrets);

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

    [Fact]
    public void Passwords_come_from_one_key_that_is_never_replaced()
    {
        var (shop, place) = (Guid.NewGuid(), _root.CreateSubdirectory("secrets"));
        ApplicationRequest Request()
        {
            var digest = "sha256:" + new string('1', 64);
            var launch = new BerthLaunch(Guid.NewGuid(), null, 8080, "/", new OciArtifact("docker-hub", "docker.io", "acme/web", digest, digest, digest, "linux/amd64", "Unknown"), "web");
            return new(new(Guid.NewGuid(), "Shop", []) { Definition = new(shop, 1) }, [new(launch, "acme/web", Variables: [new("Color", "blue"), new("KEY", "", true) { Password = "cache" }])]);
        }
        string Make(IEnvironmentSecretStore store)
        {
            var request = Request();
            Assert.True(Berths(store).MakePasswords(_org, request));
            Assert.Equal([new("Color", "blue"), new("KEY", request.Starts[0].Variables![1].Value, true)], request.Starts[0].Variables!);
            return request.Starts[0].Variables![1].Value;
        }
        var first = Make(new Files(place));
        Assert.Matches("^[0-9a-f]{48}$", first);
        Assert.Equal(first, Make(new Files(place)));

        var file = Assert.Single(place.GetFiles());
        Assert.Throws<PasswordKeyException>(() => Berths(new Files(place, readable: false)).MakePasswords(_org, Request()));
        Assert.Equal(file.Length, Assert.Single(place.GetFiles()).Length);
        Assert.Equal(first, Make(new Files(place)));
    }

    /// <summary>Keeps secrets in plain files, and can lose what it needs to read them.</summary>
    private sealed class Files(DirectoryInfo folder, bool readable = true) : IEnvironmentSecretStore
    {
        private string Path(SecretRevision revision) => System.IO.Path.Combine(folder.FullName, revision.Reference.ToString("N"));
        public void Save(Guid org, Guid environment, Guid source, SecretRevision revision, string value)
        {
            using var file = new StreamWriter(new FileStream(Path(revision), FileMode.CreateNew));
            file.Write(value);
        }
        public string? Resolve(Guid org, Guid environment, Guid source, SecretRevision revision) => readable && File.Exists(Path(revision)) ? File.ReadAllText(Path(revision)) : null;
    }

    [Fact]
    public void A_key_that_cannot_be_written_says_which_file()
    {
        var place = Directory.CreateTempSubdirectory("packboat-key-");
        try
        {
            var store = new LocalEnvironmentSecretStore(new(place.FullName), new EphemeralDataProtectionProvider());
            var revision = new SecretRevision(1, Guid.NewGuid());
            store.Save(_org, Guid.Empty, Guid.Empty, revision, "first");
            var error = Assert.Throws<IOException>(() => store.Save(_org, Guid.Empty, Guid.Empty, revision, "second"));
            var file = Assert.Single(place.GetFiles("*", SearchOption.AllDirectories));
            Assert.Contains(file.FullName, error.Message);
            Assert.Equal("first", store.Resolve(_org, Guid.Empty, Guid.Empty, revision));

            // Here the system only names the folder, because it fails before the file.
            file.Directory!.Delete(recursive: true);
            File.WriteAllText(file.Directory.FullName, "");
            error = Assert.Throws<IOException>(() => store.Save(_org, Guid.Empty, Guid.Empty, revision, "third"));
            Assert.Contains(file.FullName, error.Message);
        }
        finally { place.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_password_that_nobody_made_stops_the_container()
    {
        var digest = "sha256:" + new string('1', 64);
        var image = new OciArtifact("docker-hub", "docker.io", "acme/web", digest, digest, digest, "linux/amd64", "Unknown") { Container = new("unless-stopped", null, "", "KEY", null, "web") };
        var request = new BerthRequest(new(Guid.NewGuid(), null, 8080, "/", image, "web"), image.Image + "@" + digest, Variables: [new("KEY", "", true) { Password = "cache" }]);
        Assert.True(_berths.Accepts(_org, Guid.Empty, request));
        Assert.Null(await _berths.LaunchAsync(_org, Guid.Empty, request, TestContext.Current.CancellationToken));
        Assert.False(_berths.Accepts(_org, Guid.Empty, request with { Variables = [new("KEY", "", true)] }));
    }
}
