using Nuplane.Portal.Persistence;

internal static class EnvironmentSettingChecks
{
    internal static void Run()
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidOperationException("Environment selection or effective setting mismatch.");
        }
        var id = Guid.NewGuid();
        var primary = new SettingSlot(id, "worker", "LEVEL");
        var secondary = primary with { Variable = "TRACE_LEVEL" };
        var first = new SettingField(primary, "Reporting", "info", Guid.NewGuid(), "image", true);
        SettingField[] fields = [first, first with { Slot = secondary }];
        var follow = new SettingChoice(primary, "Follow");
        var catalog = new SettingCatalog(0, []);
        var edit = new SettingEdit(0, "SHARED", "info", true, [follow, follow with { Slot = secondary }]);
        var plan = SettingChanges.Plan(catalog, fields, edit)!;
        Check(plan is { Changed:true, Updates.Length:0, Impact.Length:2 } && catalog.Sources.Length == 0);
        catalog = plan.Catalog;
        edit = edit with { Revision = 1, Value = "debug", Choices = [] };
        SettingPlan? Review(params SettingChoice[] choices) => SettingChanges.Plan(catalog, fields, edit with { Choices = choices });
        Check(Review() is { Updates.Length:2 } both && both.Updates.Select(u => u.Launch).Distinct().Count() == 1);
        Check(Review(follow, follow) is null && Review(follow with { Slot = primary with { Variable = "PASSWORD" } }) is null);
        Check(Review(follow with { Mode = "Pin", Pin = 99 }) is null && Review(follow with { Override = "extra" }) is null);
        Check(Review(follow with { Mode = "Override", Override = " " }) is null);
        Check(Review(follow with { Mode = "Override", Override = "a\nb" }) is null);
        Check(SettingChanges.Plan(catalog, fields, edit with { Revision = 0 }) is null);
        Check(SettingChanges.Plan(catalog, fields, edit with { Name = "OTHER", Choices = [follow] }) is null);
        Check(SettingChanges.Plan(catalog, [first with { Supported = false }, fields[1]], edit) is null);
        Check(SettingChanges.Plan(catalog, fields, edit with { Value = "info" }) is { Changed:false, Updates.Length:0 });
        catalog = Review(new(primary, "Pin", 1), new(secondary, "Override", Override:"warn"))!.Catalog;
        edit = edit with { Revision = 2, Value = "trace" };
        Check(Review() is { Updates.Length:0, Changed:true });
        Check(Review(new SettingChoice(primary, "Reset")) is { Updates:[{ Before:"info", After:"trace" }] });
        Check(Review(new SettingChoice(secondary, "Saved")) is { Updates:[{ Before:"warn", After:"info" }] });
        Check(catalog.Sources.Single().Values.SequenceEqual(["info","debug"]));
        var server = Guid.NewGuid();
        var endpoint = new ConnectionEndpoint(server, "shared", new(catalog.Revision, []), [first with { Default = "shared" }]);
        var selectHost = new SettingEdit(catalog.Revision, "HOST", "shared", false, [follow], server);
        var hostPlan = endpoint.Review(catalog, selectHost)!;
        Check(hostPlan.Catalog.Sources == catalog.Sources && hostPlan.Catalog.Suggested == catalog.Suggested);
        Check(hostPlan.Catalog.Connections![server].Resolve(follow) == "shared" && catalog.Connections is null);
        Check(endpoint.Review(catalog, selectHost with { Server = Guid.NewGuid() }) is null);
        Check(endpoint.Review(catalog, selectHost with { Value = "unverified" }) is null);
        Check(endpoint.Review(catalog, selectHost with { Choices = [new(primary, "Override", Override:"unverified")] }) is null);
        Check(endpoint.Review(catalog, selectHost with { Suggested = true }) is null);
        var saved = new DefinitionReference(Guid.NewGuid(), 1);
        var grant = new SecretGrant(Guid.NewGuid(), new(saved, "worker", "AUTH"));
        var source = new SharedSecret(Guid.NewGuid(), "AUTH_KEY", 1,
            [new(1, Guid.NewGuid()), new(2, Guid.NewGuid())], [grant]);
        var use = new SecretLink("worker", "AUTH", source.Id, grant.Id, 1, source.Versions[0].Reference, false, source.Name);
        Check(source.Permits(use, saved));
        Check(!source.Permits(use with { SourceName = "DIFFERENT" }, saved));
        Check(!source.Permits(use, saved with { Version = 2 }));
        Check(!source.Permits(use with { Service = "other" }, saved));
        Check(!source.Permits(use with { Variable = "OTHER" }, saved));
        Check(!source.Permits(use with { Reference = Guid.NewGuid() }, saved));
        Check(!(source with { Grants = [grant with { Revoked = true }] }).Permits(use, saved));
        Check(!(source with { Versions = [source.Versions[0] with { Revoked = true }] }).Permits(use, saved));
        var blocked = source with { Versions = [source.Versions[0] with { Revoked = true, IssuerRevoked = true }, source.Versions[1]] };
        var pin = use with { Pinned = true };
        var release = new SecretRelease(source.Id, 2);
        Check(source.ForRelease(pin, release) == pin && !blocked.Permits(pin, saved));
        Check(blocked.ForRelease(pin, null) == pin && blocked.ForRelease(pin, release with { Source = Guid.NewGuid() }) == pin);
        var replacement = blocked.ForRelease(pin, release);
        Check(replacement is { Version:2, Pinned:true } && blocked.Permits(replacement, saved));
        Check(!(blocked with { Grants = [grant with { Revoked = true }] }).Permits(replacement, saved));
        Check(SecretPlan.Review(source, []) is { Release.Version:2, Blocked:false });
        Check(SecretPlan.Review(source with { Current = 2 }, []) is null);
        Console.WriteLine("Shared inputs, selection precedence, immutable revisions, reset, no-op and blocked changes passed.");
    }
}
