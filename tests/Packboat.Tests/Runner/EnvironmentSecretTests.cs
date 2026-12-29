using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

public sealed class EnvironmentSecretTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Guid _org = Guid.NewGuid();
    private readonly Guid _environment = Guid.NewGuid();
    private readonly Guid _source = Guid.NewGuid();
    private readonly SecretRevision _revision = new(1, Guid.NewGuid());

    public void Dispose() => _root.Delete(true);

    // The same artifacts and key ring must work when the runner starts from another folder or worktree.
    [Fact]
    public void Saved_secret_survives_a_runner_folder_change()
    {
        using var first = Runner("first");
        using var second = Runner("second");
        Store(first).Save(_org, _environment, _source, _revision, "value");
        Check(Store(second).Resolve(_org, _environment, _source, _revision) == "value");
    }

    [Fact]
    public void Resolves_only_the_exact_active_secret()
    {
        using var runner = Runner("runner");
        var store = Store(runner);
        store.Save(_org, _environment, _source, _revision, "value");
        Check(store.Resolve(_org, _environment, _source, _revision) == "value");
        Check(store.Resolve(_org, Guid.NewGuid(), _source, _revision) is null);
        Check(store.Resolve(_org, _environment, Guid.NewGuid(), _revision) is null);
        Check(store.Resolve(_org, _environment, _source, _revision with { Revoked = true }) is null);
    }

    [Fact]
    public void A_saved_secret_is_never_replaced()
    {
        using var runner = Runner("runner");
        var store = Store(runner);
        store.Save(_org, _environment, _source, _revision, "value");
        Assert.Throws<IOException>(() => store.Save(_org, _environment, _source, _revision, "other"));
        Assert.Equal("value", store.Resolve(_org, _environment, _source, _revision));
        Assert.Single(_root.GetFiles(_revision.Reference.ToString("N") + "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_made_password_belongs_to_one_application_and_one_name()
    {
        var (key, shop) = (new string('A', 64), Guid.NewGuid());
        var password = LocalBerths.Password(key, shop, "cache");
        Assert.Matches("^[0-9a-f]{48}$", password);
        Assert.Equal(password, LocalBerths.Password(key, shop, "cache"));
        Assert.Equal(4, new[] { password, LocalBerths.Password(key, shop, "queue"), LocalBerths.Password(key, Guid.NewGuid(), "cache"), LocalBerths.Password(new('B', 64), shop, "cache") }.Distinct().Count());
    }

    private static IEnvironmentSecretStore Store(ServiceProvider runner) => runner.GetRequiredService<IEnvironmentSecretStore>();

    private ServiceProvider Runner(string folder)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            { ContentRootPath = _root.CreateSubdirectory(folder).FullName });
        builder.Services.AddSingleton(new ArtifactPaths(Path.Combine(_root.FullName, "artifacts")));
        builder.Services.AddEnvironmentSecrets();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(_root.CreateSubdirectory("keys"));
        return builder.Services.BuildServiceProvider();
    }
}
