namespace Nuplane.Portal.Persistence;

// A placement identifies the runner's configuration. No cluster address or credential crosses this boundary.
public sealed record KubernetesPlacement(string Namespace, string Platform, string Identity, KubernetesProfile? Managed = null);
public sealed record KubernetesPreflight(KubernetesPlacement Target, string? Blocker = null);

// The operator can authorize one private source. A mirror only substitutes the registry host.
public sealed record KubernetesProfile(string? PullSource, string? Mirror, string? PullSecret, string? Isolation = null)
{
    public const string CpuRequest = "100m", CpuLimit = "500m", MemoryRequest = "128Mi", MemoryLimit = "512Mi";
    public bool Permits(OciSource source) =>
        (!OciSources.Local(source.Registry) || source.Id == PullSource && Mirror is not null) &&
        (source.RegistryId is null || source.Id == PullSource);

    public string Image(OciArtifact source) => (source.SourceId == PullSource && Mirror is not null
        ? Mirror + "/" + source.Repository : source.Image) + "@" + source.Digest;
}
public sealed record KubernetesPlan(KubernetesPlacement Target, ApplicationRequest Request)
{
    public static string NetworkName(Guid deployment, string service) => "pb-" + deployment.ToString("N")[..11] + "-" + service;

    public static string Address(Guid deployment, ApplicationConnection link) =>
        (link with { Provider = NetworkName(deployment, link.Provider) }).Address();

    public bool Valid(OciSource[] sources)
    {
        if (Target is null || Request is not { Application: { Definition: { Version: > 0 } version, Connections: { } links } app,
                Starts: { } starts, PreviousRevision: null } || version.Id == Guid.Empty || app.ResourceOnly || !app.IsOrdered() ||
            starts.Length != app.Members.Length || app.Revision == Guid.Empty || links.Any(e => e.Binding is not null || Target.Managed is not null && e.Port is null) ||
            app.Members.Select(m => NetworkName(app.Id, m.Service)).Distinct().Count() != starts.Length)
            return false;
        for (var i = 0; i < starts.Length; i++)
        {
            var member = app.Members[i];
            if (starts[i] is not { Launch.Source: { Container: { Volume: null, Dependency: null } settings } source,
                    Variables: { } variables, PullToken: null } start || start.Launch != member.Launch || !member.Create ||
                !member.Owned || member.ResourceKind is not null || member.NetworkName != NetworkName(app.Id, member.Service) ||
                source.Platform != Target.Platform || Target.Managed is not null && settings.Restart != "unless-stopped" ||
                !sources.Any(s => source.Matches(s) && (Target.Managed?.Permits(s) ?? s.RegistryId is null)) ||
                source.Reference != source.SourceDigest || start.Image != source.Image + "@" + source.Digest ||
                !settings.Matches(variables) || settings.Command is not null || variables.Any(variable => variable.Password is not null) || settings.User is { } uid && (!int.TryParse(uid, out var u) || u < 0))
                return false;
            if (member.DatabaseGrant is { } grant && (!grant.Valid() || grant.Definition != version ||
                member.Service != grant.Consumer || grant.Image != new ImageIdentity(source.Registry, source.Repository, source.SourceDigest) ||
                variables.Any(v => new[] { "HOST", "USER", "PASSWORD", "DATABASE" }.Any(k => v.Name == grant.Binding.Prefix + k))))
                return false;
            if (links.Where(e => e.Consumer == member.Service).Any(e =>
                    !variables.Contains(new ContainerVariable(e.Variable, Address(app.Id, e))))) return false;
        }
        return true;
    }
}
