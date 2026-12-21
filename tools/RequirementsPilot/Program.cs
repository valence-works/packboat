using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;
using static Nuplane.Portal.Persistence.WorkbenchProjection;

// Local-only adapter for independently reviewed local images. No registry pull or hosted API.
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
    if (args is ["probe", _, _, _, _, _, var container])
    {
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await ActiveDeployment.ReadyAsync(container, ct);
        return 0;
    }
    var change = args is ["review-change" or "apply-change", _, _, _, _, _, _];
    if (!change && args is not ["review" or "apply", _, _, _, _, _] and not ["local-profile", _, _]) throw new InvalidDataException();
    if (new FileInfo(args[2]).Length is <= 0 or > 16384) throw new InvalidDataException();
    var bytes = File.ReadAllBytes(args[2]);
    var manifest = JsonSerializer.Deserialize<Requirements>(bytes, json)!;
    // The operator's approval is independent of the manifest supplied for this deployment.
    var target = manifest.Targets.Single();
    var approved = new[] { "approved-image.json", "approved-rivetline.json" }.Select(name =>
    {
        using var pinned = typeof(Requirements).Assembly.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<ApprovedImage>(pinned, json)!;
    }).Single(pin => pin.ImageDigest == target.ImageDigest);
    var settings = manifest.Settings(approved);
    if (args[0] == "local-profile")
    {
        if (manifest.Split) throw new InvalidDataException();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            preset = manifest.Application, revision = manifest.Mapping.Revision, requirements = Sha256(bytes),
            image = target.ImageDigest, requiredSettings = Requirements.HostSecrets, connectionVariable = "ConnectionStrings__Shared",
            targets = new[] { new { id = target.Id, port = 8080, readiness = "/health/ready",
                environment = settings.Append("Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate")
                    .ToDictionary(s => s.Split('=', 2)[0], s => s.Split('=', 2)[1]) } }
        }, json));
        return 0;
    }
    var placementBytes = File.ReadAllBytes(args[3]);
    var placement = JsonSerializer.Deserialize<TemplatePlacement>(placementBytes, json)!;
    var profile = new WorkbenchProjectionAuthority.SharedProfile(Sha256(bytes),
        Sha256(JsonSerializer.SerializeToUtf8Bytes(settings)), target.Platform, Requirements.HostSecrets,
        manifest.Split, change ? args[6] : null);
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
    var assignment = projection.Assignments[0];
    var secondary = manifest.Split ? projection.Assignments[1] : null;
    Task<ActiveDeployment> ActiveAsync() =>
        ActiveDeployment.ReadAsync(args[6], target.ImageDigest, resolved.Continuity, ct);
    var active = change ? await ActiveAsync() : null;
    var review = new
    {
        organization = org, placement, approved.ImageIndex, manifest.Application, manifest.PlanDigest, manifest.Mapping, target,
        manifest.RequirementsList, projection, grant, active, resolved.Databases
    };
    var reviewed = JsonSerializer.SerializeToUtf8Bytes(review, json);
    if (args[0] is "review" or "review-change")
    {
        File.WriteAllBytes(args[5], reviewed);
        return 0;
    }
    if (!File.ReadAllBytes(args[5]).AsSpan().SequenceEqual(reviewed)) throw new InvalidDataException();

    async Task<WorkbenchProjectionAuthority.Inputs> ConfirmAsync()
    {
        var current = await authority.ResolveSharedAsync(org, placement, profile, true, ct);
        if (!File.ReadAllBytes(args[2]).AsSpan().SequenceEqual(bytes) ||
            !File.ReadAllBytes(args[3]).AsSpan().SequenceEqual(placementBytes) ||
            !File.ReadAllBytes(args[5]).AsSpan().SequenceEqual(reviewed) ||
            current.Review != resolved.Review || current.Continuity != resolved.Continuity ||
            active is not null && await ActiveAsync() != active) throw new InvalidDataException();
        return current;
    }

    var inputs = await ConfirmAsync();
    var launch = Guid.NewGuid();
    var name = active is null ? $"acs54-{placement.Id:N}" : $"acs55-{active.Launch:N}";
    List<string> create = ["container", "create", "--pull=never", "--name", name,
         "--label", $"io.packboat.launch={launch:D}", "--label", $"io.packboat.environment={placement.EnvironmentId:D}",
         "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--volume", active is null ? "/app/data" : active.Volume + ":/app/data"];
    if (secondary is not null)
        create.AddRange(["--label", "io.packboat.continuity=" + inputs.Continuity,
                         "--label", $"io.packboat.secondary={secondary.Connection.Id:D}"]);
    var created = await LocalBerths.CreateWithEnvironmentAsync(create, approved.ImageIndex, inputs.NetworkId,
        inputs.Environment.Concat(settings), ct);
    var id = created.Out.Trim();
    var handedOff = false;
    try
    {
        var actual = await LocalBerths.RequireAsync(["container", "inspect", "--format",
            "{{.ImageManifestDescriptor.Digest}}", id], "Missing manifest.", ct);
        if (actual.Out.Trim() != target.ImageDigest) throw new InvalidDataException();
        await ConfirmAsync();
        if (active is null)
        {
            await LocalBerths.RequireAsync(["container", "start", id], "Launch failed.", ct);
            await ActiveDeployment.ReadyAsync(id, ct);
        }
        else
        {
            handedOff = true;
            if (!await active.ReplaceAsync(id, ct))
            {
                var recovered = await ActiveAsync();
                Console.WriteLine(JsonSerializer.Serialize(new { recovered, candidate = id,
                    imageDigest = actual.Out.Trim(), reviewDigest = Sha256(reviewed) }, json));
                return 3;
            }
            await LocalBerths.RequireAsync(["container", "rm", active.Container], "Retirement failed.", ct);
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            launch, environment = placement.EnvironmentName, placement.EnvironmentId, placementId = placement.Id,
            manifest.PlanDigest, profile.ManifestSha256, approved.ImageIndex, imageDigest = actual.Out.Trim(), reviewDigest = Sha256(reviewed),
            assignment.Selection.Kind, connectionId = assignment.Connection.Id, assignment.Connection.ResourceId,
            connectionRevision = assignment.Connection.Revision, logicalConnection = manifest.Connections[0].Id,
            container = id, secondary, previous = active, resolved.Databases,
            consumers = manifest.RequirementsList.Select(r => r.Consumer)
        }, json));
        return 0;
    }
    catch
    {
        if (!handedOff) await LocalBerths.DockerAsync(["container", "rm", "-f", "-v", id], CancellationToken.None);
        else
        {
            Console.Error.WriteLine("Replacement or recovery incomplete. Inspect the placement before retrying.");
            return 4;
        }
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
    string ImageIndex, string ImageDigest, string[] Consumers, string SplitPlanDigest);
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

    internal bool Split => Connections.Length == 2;

    internal string[] Settings(ApprovedImage approved)
    {
        if (Schema != "acs/application-requirements/pilot-1" || Application != approved.Application ||
            PlanDigest != (Split ? approved.SplitPlanDigest : approved.PlanDigest) || Mapping != approved.Mapping ||
            Targets is not [{ Id: "server", Platform: "linux/arm64" } server] || server.ImageDigest != approved.ImageDigest ||
            Connections is not [{ Id: "primary", Type: "relational", Provider: "postgresql", Roles: ["read-write"] } store, ..] ||
            Connections.Length > 2 || Split && Connections[1] is not
                { Id: "secondary", Type: "relational", Provider: "postgresql", Roles: ["read-write"] } ||
            !RequirementsList.Select(r => r.Consumer).Order(StringComparer.Ordinal).SequenceEqual(approved.Consumers) ||
            RequirementsList.Any(r => r != new Requirement(Targets[0].Id, r.Consumer, "store", "persistence",
                store.Type, store.Provider, "read-write",
                Split && r.Consumer == "example/decisions" ? "secondary" : store.Id,
                Split && r.Consumer == "example/decisions" ? "explicit" : "default", "deployment")))
            throw new InvalidDataException();
        string[] exceptions = Split ? [
            "Elsa__Persistence__Resources__secondary__Provider=PostgreSql",
            "Elsa__Persistence__Resources__secondary__ConnectionName=Separate",
            "CShells__Shells__default__Configuration__Elsa__Persistence__Bindings__DecisionsEntityFrameworkCore=secondary"
        ] : [];
        return [
            .. exceptions,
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
