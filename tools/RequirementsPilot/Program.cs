using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;
using static Nuplane.Portal.Persistence.WorkbenchProjection;

// Local-only adapter for the reviewed Phase 5.3 image. No registry pull or hosted API.
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct = timeout.Token;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
};
try
{
    var org = Guid.Parse(args[1]);
    if (args is ["engine", _])
    {
        Console.WriteLine((await LocalMonitoring.TargetAsync(org, ct)).Id);
        return 0;
    }
    if (args is not ["review" or "apply", _, _, _, _, _]) throw new InvalidDataException();
    var bytes = File.ReadAllBytes(args[2]);
    var manifest = JsonSerializer.Deserialize<Requirements>(bytes, json)!;
    // The operator's approval is independent of the manifest supplied for this deployment.
    using var pinned = typeof(Requirements).Assembly.GetManifestResourceStream("approved-image.json")!;
    var approved = JsonSerializer.Deserialize<ApprovedImage>(pinned, json)!;
    var settings = manifest.Settings(approved);
    var target = manifest.Targets.Single();
    var placement = JsonSerializer.Deserialize<TemplatePlacement>(File.ReadAllBytes(args[3]), json)!;
    var profile = new WorkbenchProjectionAuthority.SharedProfile(Sha256(bytes),
        Sha256(JsonSerializer.SerializeToUtf8Bytes(settings)), target.Platform, Requirements.HostSecrets);
    var token = Environment.GetEnvironmentVariable("PACKBOAT_PILOT_TOKEN");
    if (string.IsNullOrWhiteSpace(token)) throw new InvalidDataException();
    var config = new ConfigurationManager
    {
        ["Runner:Token"] = token, ["Runner:WorkbenchPostgres:AuthorityFile"] = Path.GetFullPath(args[4])
    };
    var authority = new WorkbenchProjectionAuthority(config);
    var resolved = await authority.ResolveSharedAsync(org, placement, profile, false, ct);
    if (resolved.Review is not { State: "resolved", Projection: { } projection, Target: { } grant })
        throw new InvalidDataException();
    var assignment = projection.Assignments.Single();
    var review = new
    {
        organization = org, placement, approved.ImageIndex, manifest.Application, manifest.PlanDigest, manifest.Mapping, target,
        manifest.RequirementsList, projection, grant
    };
    var reviewed = JsonSerializer.SerializeToUtf8Bytes(review, json);
    if (args[0] == "review")
    {
        File.WriteAllBytes(args[5], reviewed);
        return 0;
    }
    if (!File.ReadAllBytes(args[5]).AsSpan().SequenceEqual(reviewed)) throw new InvalidDataException();

    async Task<WorkbenchProjectionAuthority.Inputs> ConfirmAsync()
    {
        var current = await authority.ResolveSharedAsync(org, placement, profile, true, ct);
        if (current.Review != resolved.Review) throw new InvalidDataException();
        return current;
    }

    var inputs = await ConfirmAsync();
    var launch = Guid.NewGuid();
    var created = await LocalBerths.CreateWithEnvironmentAsync(
        ["container", "create", "--pull=never", "--name", $"acs54-{placement.Id:N}",
         "--label", $"io.packboat.launch={launch:D}", "--label", $"io.packboat.environment={placement.EnvironmentId:D}",
         "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--volume", "/app/data"],
        approved.ImageIndex, inputs.NetworkId, inputs.Environment.Concat(settings), ct);
    var id = created.Out.Trim();
    try
    {
        var actual = await LocalBerths.RequireAsync(["container", "inspect", "--format",
            "{{.ImageManifestDescriptor.Digest}}", id], "Missing manifest.", ct);
        if (actual.Out.Trim() != target.ImageDigest) throw new InvalidDataException();
        await ConfirmAsync();
        await LocalBerths.RequireAsync(["container", "start", id], "Launch failed.", ct);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            launch, environment = placement.EnvironmentName, placement.EnvironmentId, placementId = placement.Id,
            manifest.PlanDigest, profile.ManifestSha256, approved.ImageIndex, imageDigest = actual.Out.Trim(), reviewDigest = Sha256(reviewed),
            assignment.Selection.Kind, connectionId = assignment.Connection.Id, assignment.Connection.ResourceId,
            connectionRevision = assignment.Connection.Revision, logicalConnection = manifest.Connections.Single().Id,
            consumers = manifest.RequirementsList.Select(r => r.Consumer)
        }, json));
        return 0;
    }
    catch
    {
        await LocalBerths.DockerAsync(["container", "rm", "-f", "-v", id], CancellationToken.None);
        throw;
    }
}
catch (Exception)
{
    // Do not surface access files, process diagnostics or connection values.
    Console.Error.WriteLine("Refused. Check the reviewed manifest, placement and disposable PostgreSQL grant.");
    return 2;
}

internal sealed record Mapping(string Id, string Revision, string Sha256);
internal sealed record ApprovedImage(string Application, string PlanDigest, Mapping Mapping,
    string ImageIndex, string ImageDigest, string[] Consumers);
internal sealed record Target(string Id, string Platform, string ImageDigest);
internal sealed record Connection(string Id, string Type, string Provider, string[] Roles);
internal sealed record Requirement(string Target, string Consumer, string Slot, string Category, string Type,
    string Provider, string Role, string Connection, string Source, string Stage);
internal sealed record Requirements(string Schema, string Application, string PlanDigest, Mapping Mapping,
    Target[] Targets, Connection[] Connections, [property: JsonPropertyName("requirements")] Requirement[] RequirementsList)
{
    private const string Identity = "CShells__Shells__default__Features__FoundationIdentity";
    internal static readonly string[] HostSecrets = [Identity + "OpenIddict__SigningKey", Identity + "OpenIddict__EncryptionKey",
        Identity + "AspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword"];

    internal string[] Settings(ApprovedImage approved)
    {
        if (Schema != "acs/application-requirements/pilot-1" || Application != approved.Application ||
            PlanDigest != approved.PlanDigest || Mapping != approved.Mapping ||
            Targets is not [{ Id: "server", Platform: "linux/arm64" } server] || server.ImageDigest != approved.ImageDigest ||
            Connections is not [{ Id: "primary", Type: "relational", Provider: "postgresql", Roles: ["read-write"] } store] ||
            !RequirementsList.Select(r => r.Consumer).Order(StringComparer.Ordinal).SequenceEqual(approved.Consumers) ||
            RequirementsList.Any(r => r != new Requirement(Targets[0].Id, r.Consumer, "store", "persistence",
                store.Type, store.Provider, "read-write", store.Id, "default", "deployment")))
            throw new InvalidDataException();
        return [
            $"Elsa__Persistence__DefaultResource={store.Id}",
            $"Elsa__Persistence__Resources__{store.Id}__Provider=PostgreSql",
            $"Elsa__Persistence__Resources__{store.Id}__ConnectionName=Shared",
            "ASPNETCORE_ENVIRONMENT=Development", "DOTNET_ENVIRONMENT=Development",
            "Elsa__Authentication__Enabled=true", "Elsa__Identity__OpenIddict__EntityFrameworkCore__Enabled=true",
            "ConnectionStrings__Elsa=Data Source=/app/data/auxiliary.db",
            "Elsa__Persistence__EntityFramework__Migrate__GuardFeatureActivation=true",
            Identity + "OpenIddict__IsDevelopmentOrDemo=false",
            Identity + "OpenIddict__ConnectionString=Data Source=/app/data/identity.db",
            Identity + "OpenIddict__AutoMigrate=true",
            Identity + "AspNetCoreIdentityEntityFrameworkCore__SeedAdminUserName=admin",
            Identity + "AspNetCoreIdentityEntityFrameworkCore__SeedAdminEmail=fixture@local.invalid"
        ];
    }
}
