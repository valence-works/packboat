using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

// The same artifacts and key ring must work when the runner starts from another folder or worktree.
var root = Directory.CreateTempSubdirectory("packboat-secret-checks-");
try
{
    var keys = root.CreateSubdirectory("keys");
    var paths = new ArtifactPaths(Path.Combine(root.FullName, "artifacts"));
    Guid org = Guid.NewGuid(), environment = Guid.NewGuid(), source = Guid.NewGuid();
    var revision = new SecretRevision(1, Guid.NewGuid());
    var value = Guid.NewGuid().ToString("N");

    IEnvironmentSecretStore Store(string folder)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            { ContentRootPath = root.CreateSubdirectory(folder).FullName });
        builder.Services.AddSingleton(paths);
        builder.Services.AddEnvironmentSecrets();
        builder.Services.AddDataProtection().PersistKeysToFileSystem(keys);
        return builder.Build().Services.GetRequiredService<IEnvironmentSecretStore>();
    }

    Store("first").Save(org, environment, source, revision, value);
    var moved = Store("second");
    Check(moved.Resolve(org, environment, source, revision) == value, "A runner in another folder cannot read the saved secret.");
    Check(moved.Resolve(org, Guid.NewGuid(), source, revision) is null, "A secret crossed environments.");
    Check(moved.Resolve(org, environment, Guid.NewGuid(), revision) is null, "A secret crossed sources.");
    Check(moved.Resolve(org, environment, source, revision with { Revoked = true }) is null, "A revoked secret was read.");
    Console.WriteLine("Protected secrets survive a runner folder change and stay scoped.");
}
finally { root.Delete(true); }

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}
