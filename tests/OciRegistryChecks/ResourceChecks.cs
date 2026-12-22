using Nuplane.Portal.Persistence;

internal static class ResourceChecks
{
    public static void Run()
    {
        static void Require(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Unexpected workspace binding contract.");
        }
        var p = DatabaseProviders.Mongo;
        var storage = new ContainerVolume("db-data", p.Mount, Guid.NewGuid(), "New");
        var db = new OciArtifact("docker-hub", "docker.io", p.Repository, p.Digest, p.Digest,
            "sha256:" + new string('a',64), "linux/arm64", "Unknown")
        {
            Container = new("unless-stopped", p.RunAs, p.AdminKey, p.PasswordKey, storage, "db")
        };
        var resource = new ApplicationMember(new(Guid.NewGuid(), null, null, null, db, "db"), true, true, ResourceKind:p.Id);
        var owner = new ContainerApplication(Guid.NewGuid(), "db", [resource], ResourceOnly:true);
        Require(owner.IsOrdered());
        Require(!(owner with { Members = [resource with { Owned = false }] }).IsOrdered());
        Require(!p.Matches(resource.Launch with { Source = db with { Reference = "latest" } }));
        Require(!p.Matches(resource.Launch with { ContainerPort = p.Port }));
        var binding = new ResourceBinding("notes", p.Prefix, Guid.NewGuid(), Guid.NewGuid());
        Require(binding.ValidInput());
        Require(!(binding with { Scope = "other/db" }).ValidInput());
        Require(!(binding with { Prefix = "BAD=" }).ValidInput());
        Require((binding with { Credential = Guid.NewGuid() }).Database == binding.Database);
        Require((binding with { Id = Guid.NewGuid() }).Resolve(resource) is null);
        var allocation = binding.Resolve(resource)!;
        Require(allocation.Database == binding.Database && allocation.Username == binding.Username);
        Require(allocation.Allocation!.Id != binding.Id && allocation.Allocation.Volume == storage.Id);
        var rotated = allocation.Rebind("notes", Guid.NewGuid());
        Require(rotated.Username != allocation.Username && rotated.Allocation == allocation.Allocation);
        var other = rotated.Rebind("archive", Guid.NewGuid());
        Require(other.Allocation != allocation.Allocation && other.Rebind("notes", Guid.NewGuid()).Allocation == allocation.Allocation);
        Require((allocation with { Id=Guid.NewGuid() }).Allocation == allocation.Allocation);
        Require((allocation with { Database = "notes_" + Guid.NewGuid().ToString("N") }).Resolve(resource) is null);
        Require(allocation.Resolve(resource with { Launch=resource.Launch with { Id=Guid.NewGuid() } }) is null);
        Require(ResourceBinding.CreatePrivate("notes", p.Prefix, resource).Allocation != ResourceBinding.CreatePrivate("notes", p.Prefix, resource).Allocation);
        var values = binding.Variables("db", "transient-password");
        var image = db with { Repository = "sample", Container = new("no", null, ContainerSettings.Names(values,false),
            ContainerSettings.Names(values,true), null, "client", new("db",resource.Launch.Id)) };
        var client = new ApplicationMember(new(Guid.NewGuid(), null, 8080, "/", image, "client"), true, true, "/health");
        var edge = new ApplicationConnection("client", "db", p.Prefix + "HOST", "host", p.Port, binding);
        var app = new ContainerApplication(Guid.NewGuid(), "reader", [resource with { Create=false, Owned=false },client],
            Connections:[edge], Revision:Guid.NewGuid());
        Require(app.IsOrdered());
        var org = Guid.NewGuid();
        var version = new DefinitionReference(Guid.NewGuid(), 1);
        var recipient = new GrantRecipient(version, "Reporting", "client", "documents", p.Id, p.Prefix,
            new(image.Registry, image.Repository, image.SourceDigest));
        var grant = new DatabaseGrant(Guid.NewGuid(), org, DatabaseGrant.Local, DatabaseGrant.Docker,
            allocation.Allocation, allocation.Scope, "Writer", recipient, "Active");
        var read = edge with { Binding = grant.Bind() };
        var reader = app with { Definition = version, Connections = [read] };
        Require(reader.IsOrdered() && grant.Matches(org,reader,read));
        Require(!grant.Matches(Guid.NewGuid(),reader,read));
        Require(!(grant with { Environment = "other" }).Matches(org,reader,read));
        Require(!(grant with { Target = "other" }).Matches(org,reader,read));
        Require(!(grant with { State = "Revoking" }).Matches(org,reader,read));
        Require(!grant.Matches(org,reader with { Definition = version with { Version = 2 } },read));
        Require(!grant.Matches(org,reader,read with { Binding=read.Binding! with { Requirement = "other" } }));
        Require(!(grant with { Recipient=recipient with { Consumer="another" } }).Matches(org,reader,read));
        Require(!(grant with { Recipient=recipient with { Image=recipient.Image with { Repository="another" } } }).Matches(org,reader,read));
        Require(!grant.Permits(org,version,"client","documents",resource));
        Require(grant.Bind().Credential != read.Binding!.Credential);
        Require(app.ResolveAllocations()!.Connections![0].Binding == allocation);
        Require((app with { Members = [client] }).ResolveAllocations() is null);
        Require((app with { Members = [resource, resource, client] }).ResolveAllocations() is null);
        Require(!(app with { Connections = [] }).IsOrdered());
        Require(!(app with { Connections = [edge with { Port=1 }] }).IsOrdered());
        Require(!(app with { Connections = [edge with { Binding=binding with { Credential=Guid.Empty } }] }).IsOrdered());
        Require(!(app with { Connections = [edge with { Provider="missing" }] }).IsOrdered());
        var json = PortalJson.Encode(app);
        Require(!json.Contains("transient-password") && PortalJson.Decode<ContainerApplication>(json).IsOrdered());
        string Impact(params ContainerApplication[] apps) => BindingChange.Fingerprint(apps,resource.Launch.Id);
        Require(Impact(app,owner) == Impact(owner,app));
        Require(Impact(app,owner) != Impact(owner));
        Require(Impact(app,owner) != Impact(owner,app with { Revision=Guid.NewGuid() }));
        Console.WriteLine("Workspace resources, binding identity, review impact, private endpoints and receipt redaction passed.");
    }
}
