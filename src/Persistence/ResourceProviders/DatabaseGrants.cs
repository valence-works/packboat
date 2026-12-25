namespace Nuplane.Portal.Persistence;

// A recipient is always derived from an immutable, workspace-owned definition.
public sealed record GrantRecipient(DefinitionReference Version, string Name, string Consumer, string Requirement,
    string Kind, string Prefix, ImageIdentity Image)
{
    public static IEnumerable<GrantRecipient> From(SavedDefinition saved)
    {
        foreach (var edge in saved.Definition.Connections.Where(e => e.Binding is not null))
            yield return new(saved.Reference, saved.Definition.Name, edge.Consumer, edge.Provider,
                saved.Definition.Resources.Single(r => r.Name == edge.Provider).Kind, edge.Binding!.Prefix,
                saved.Definition.Services.Single(s => s.Name == edge.Consumer).Image);
    }
}

public sealed record IssueDatabaseGrant(Guid Writer, Guid Revision, Guid Allocation, GrantRecipient Recipient);
public sealed record RevokeDatabaseGrant(Guid Id, Guid[] Bindings);
public sealed record DatabaseGrant(Guid Id, Guid Workspace, string Environment, string Target, DatabaseAllocation Allocation, string Scope,
    string Source, GrantRecipient Recipient, string State)
{
    public const string Local = "local";
    public const string Docker = "local-docker";

    public bool Permits(Guid org, DefinitionReference? version, string service, string requirement, ApplicationMember server, Guid? environment = null) =>
        Id != Guid.Empty && State == "Active" && Workspace == org && Environment == (environment?.ToString("D") ?? Local) && Target == Docker &&
        Recipient.Version == version && Recipient.Consumer == service && Recipient.Requirement == requirement &&
        !server.Owned && server.ResourceKind == Recipient.Kind && Allocation.Matches(server);

    public ResourceBinding Bind() => new(Scope, Recipient.Prefix, Guid.NewGuid(), Guid.NewGuid())
    {
        Database = Allocation.PhysicalName, Allocation = Allocation, GrantId = Id, Requirement = Recipient.Requirement
    };

    public bool Matches(Guid org, ContainerApplication app, ApplicationConnection edge)
    {
        var b = edge.Binding!;
        var server = app.Members.Single(m => m.Service == edge.Provider);
        var source = app.Members.Single(m => m.Service == edge.Consumer).Launch.Source!;
        return b.GrantId == Id && b.Allocation == Allocation && b.Prefix == Recipient.Prefix &&
            b.Requirement is { } requirement && Permits(org, app.Definition, edge.Consumer, requirement, server, app.Environment?.Id) &&
            new ImageIdentity(source.Registry, source.Repository, source.SourceDigest) == Recipient.Image;
    }
}
