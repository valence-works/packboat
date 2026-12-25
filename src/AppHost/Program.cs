var app = DistributedApplication.CreateBuilder(args);
if (!app.ExecutionContext.IsRunMode)
    throw new InvalidOperationException("The AppHost defines the local development topology.");

var root = Path.GetFullPath(Path.Combine(app.AppHostDirectory, "../../.artifacts/dev"));
Directory.CreateDirectory(root);
var connection = $"Data Source={Path.Combine(root, "portal.db")};Foreign Keys=True";
var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
var keyPath = Path.Combine(root, "workspace.key");
if (!File.Exists(keyPath))
{
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    using var writer = new StreamWriter(new FileStream(keyPath, options));
    writer.Write(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
}
var workspaceKey = File.ReadAllText(keyPath);

var keycloak = app.AddContainer("keycloak", "quay.io/keycloak/keycloak", "26.5.6")
    .WithBindMount(Path.Combine(app.AppHostDirectory, "Realms"), "/opt/keycloak/data/import", isReadOnly: true)
    .WithArgs("start-dev", "--import-realm")
    .WithHttpEndpoint(port: 5319, targetPort: 8080, isProxied: false)
    .WithHttpHealthCheck("/realms/nuplane/.well-known/openid-configuration");
var registryVolume = "packboat-registry-" +
    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root)))[..16];
var registry = app.AddContainer("registry", "registry", "2")
    .WithVolume(registryVolume, "/var/lib/registry")
    .WithHttpEndpoint(port: 5318, targetPort: 5000, isProxied: false);
var runner = app.AddProject<Projects.Runner>("runner")
    .WithHttpEndpoint(port: 5317, name: "http", isProxied: false)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Runner__Token", token)
    .WithEnvironment("Runner__PresetRoot", app.Configuration["Runner:PresetRoot"] ?? "")
    .WithEnvironment("Runner__Registry", "localhost:5318")
    .WithEnvironment("Portal__Artifacts", root)
    .WithHttpHealthCheck("/health")
    .WaitFor(registry);
var portal = app.AddProject<Projects.Portal>("portal")
    .WithHttpEndpoint(port: 5316, name: "http", isProxied: false)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("ConnectionStrings__Portal", connection)
    .WithEnvironment("Portal__Artifacts", root)
    .WithEnvironment("Portal__Seed", "true")
    .WithEnvironment("Workspace__CredentialKey", workspaceKey)
    .WithEnvironment("Workspace__DevelopmentRegistry", "localhost:5318")
    .WithEnvironment("Berth__Endpoint", "http://localhost:5317/")
    .WithEnvironment("Berth__Token", token)
    .WithEnvironment("Identity__Authority", "http://localhost:5319/realms/nuplane")
    .WithEnvironment("Identity__ClientSecret", "nuplane-local-development")
    .WithEnvironment("Identity__OperatorSubjects__0", "33333333-3333-4333-8333-333333333333")
    .WithHttpHealthCheck("/health")
    .WaitFor(keycloak);
app.AddProject<Projects.Worker>("worker")
    .WithHttpEndpoint(name: "http", isProxied: false)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("ConnectionStrings__Portal", connection)
    .WithEnvironment("Portal__Artifacts", root)
    .WithEnvironment("Runner__Token", token)
    .WithEnvironment("Runner__Endpoint", "http://localhost:5317/")
    .WithEnvironment("Runner__PortalEndpoint", "http://localhost:5316/")
    .WithEnvironment("Workspace__CredentialKey", workspaceKey)
    .WithEnvironment("Workspace__DevelopmentRegistry", "localhost:5318")
    .WaitFor(runner)
    .WaitFor(portal);
app.AddViteApp("web", "../Web").WithEndpoint("http", endpoint =>
    {
        endpoint.Port = 5315;
        endpoint.IsProxied = false;
    })
    .WithEnvironment("PORTAL_API_URL", "http://localhost:5316")
    .WaitFor(portal);

app.Build().Run();
