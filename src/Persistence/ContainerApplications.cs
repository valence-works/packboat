namespace Nuplane.Portal.Persistence;

public sealed record DescriptorReference(string Origin, string Name, string Digest);

// A member pins one launch. Neither values nor registry credentials belong in the receipt.
public sealed record ApplicationMember(BerthLaunch Launch, bool Owned, bool Create, string? ReadinessPath = null, string? ResourceKind = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DescriptorReference? Descriptor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NetworkName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public KubernetesGrant? DatabaseGrant { get; init; }
    public string Service => Launch.Source!.Container!.ServiceName!;

    public bool ValidReadiness() => ReadinessPath is null || Launch is { ContainerPort: not null, AppPath: not null } &&
        ReadinessPath is { Length: > 0 and <= 240 } && ReadinessPath.StartsWith('/') && !ReadinessPath.StartsWith("//", StringComparison.Ordinal) &&
        !ReadinessPath.Contains('\\') && !ReadinessPath.Any(char.IsControl) && !ReadinessPath.Contains('?') && !ReadinessPath.Contains('#');
}

public sealed record ApplicationConnection(string Consumer, string Provider, string Variable, string Format, int? Port, ResourceBinding? Binding = null)
{
    public string Address() => Format switch
    {
        "host" => Provider,
        "port" => Port!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "host-port" => $"{Provider}:{Port}",
        _ => $"{Format}://{Provider}:{Port}"
    };

    public bool IsValid() => ContainerSettings.ValidService(Consumer) && ContainerSettings.ValidService(Provider) &&
        Consumer != Provider && ContainerSettings.ValidKey(Variable) &&
        (Format == "host" ? Port is null or >= 1 and <= 65535 :
            Format is "http" or "https" or "tcp" or "host-port" or "port" && Port is >= 1 and <= 65535);
}

public sealed record DockerPlacement(Guid Id, string Name, int Revision, string Engine, bool FirstUse);

public sealed record ContainerApplication(Guid Id, string Name, ApplicationMember[] Members, string? Profile = null,
    ApplicationConnection[]? Connections = null, Guid Revision = default, bool ResourceOnly = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DefinitionReference? Definition { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SettingsVersion { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SecretLink[]? SecretLinks { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DockerPlacement? Environment { get; init; }
    public const int MaxMembers = 32;

    // Resolve only exact recorded ownership. Leave the historical file unchanged on read.
    public ContainerApplication? ResolveAllocations()
    {
        if (Connections?.Any(e => e.Binding is not null) != true) return this;
        var edges = Connections.ToArray();
        for (var i = 0; i < edges.Length; i++)
        {
            var edge = edges[i];
            if (edge.Binding is not { } binding) continue;
            if (Members.Where(m => m.Service == edge.Provider).ToArray() is not [var server] ||
                binding.Resolve(server) is not { } resolved) return null;
            edges[i] = edge with { Binding = resolved };
        }
        return this with { Connections = edges };
    }

    public bool IsOrdered()
    {
        if (Id == Guid.Empty || Members is not { Length: > 0 and <= MaxMembers } || Name is not { Length: > 0 and <= 80 } ||
            Name != Name.Trim() || Name.Any(char.IsControl) || Connections is { Length: > 256 }) return false;
        var seen = new Dictionary<string, Guid>();
        var launches = new HashSet<Guid>();
        var volumes = new HashSet<string>();
        var edges = Connections ?? [];
        if (edges.Any(e => e is null || !e.IsValid()) ||
            edges.DistinctBy(e => (e.Consumer, e.Variable)).Count() != edges.Length) return false;
        foreach (var member in Members)
        {
            if (member?.Launch is not { Source.Container.ServiceName: not null } launch || !launch.IsValid() ||
                !member.ValidReadiness() || !launches.Add(launch.Id)) return false;
            var settings = launch.Source!.Container!;
            if (settings.Volume is { } volume && !volumes.Add(volume.Name)) return false;
            if (member.Create && (!member.Owned || settings.Dependency?.All().Any(dep => seen.GetValueOrDefault(dep.Name) != dep.LaunchId) == true)) return false;
            if (edges.Any(e => e.Consumer == member.Service && !seen.ContainsKey(e.Provider)) ||
                !seen.TryAdd(member.Service, launch.Id)) return false;
        }
        if (ResourceOnly && (Members.Length != 1 || Members[0].ResourceKind is null || !Members[0].Owned)) return false;
        if (Members.Any(m => m.ResourceKind is not null && DatabaseProviders.Find(m.ResourceKind)?.Matches(m.Launch) != true))
            return false;
        if (edges.Any(e => !seen.ContainsKey(e.Consumer)) ||
            edges.Where(e => e.Binding is not null).GroupBy(e => e.Consumer).Any(g => g.Count() > 1) ||
            !ResourceOnly && Members.Any(m => m.ResourceKind is not null &&
                !edges.Any(e => e.Provider == m.Service && e.Binding is not null))) return false;
        foreach (var edge in edges.Where(e => e.Binding is not null))
        {
            var b = edge.Binding!;
            var provider = Members.Single(m => m.Service == edge.Provider);
            var consumer = Members.SingleOrDefault(m => m.Service == edge.Consumer);
            if (b.Resolve(provider) is null ||
                DatabaseProviders.Find(provider.ResourceKind) is not { } definition || definition.Port != edge.Port || edge.Format != "host" ||
                edge.Variable != b.Names.First || consumer is not { Owned: true, ResourceKind: null } ||
                b.Variables("", "").Any(v => v.Secret && !consumer.Launch.Source!.Container!.Secrets.Split(", ").Contains(v.Name))) return false;
        }
        return true;
    }
}

public sealed record ApplicationRequest(ContainerApplication Application, BerthRequest[] Starts, Guid? PreviousRevision = null);
public sealed record ApplicationReceipt(ContainerApplication Application, string Phase, string? Error = null);
public sealed record ApplicationObservation(ApplicationReceipt Receipt, string Status, string[] States, int? Port,
    int?[]? Ports = null, string?[]? Checks = null, Dictionary<string,string>? ConnectionHosts = null);
