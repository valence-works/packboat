using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class EnvironmentSettingTests
{
    private static readonly SettingSlot Primary = new(Guid.NewGuid(), "worker", "LEVEL");
    private static readonly SettingSlot Secondary = Primary with { Variable = "TRACE_LEVEL" };
    private static readonly SettingField First = new(Primary, "Reporting", "info", Guid.NewGuid(), "image", true);
    private static readonly SettingField[] Fields = [First, First with { Slot = Secondary }];
    private static readonly SettingChoice Follow = new(Primary, "Follow");
    private static readonly SettingEdit Create = new(0, "SHARED", "info", true, [Follow, Follow with { Slot = Secondary }]);
    private static readonly SettingEdit ToDebug = Create with { Revision = 1, Value = "debug", Choices = [] };

    /// <summary>Revision 1: both fields follow SHARED.</summary>
    private static SettingCatalog Following() => SettingChanges.Plan(new(0, []), Fields, Create)!.Catalog;

    /// <summary>Revision 2: one field is pinned to the first value and the other overrides it.</summary>
    private static SettingCatalog PinnedAndOverridden() => SettingChanges.Plan(Following(), Fields,
        ToDebug with { Choices = [new(Primary, "Pin", 1), new(Secondary, "Override", Override: "warn")] })!.Catalog;

    private static SettingPlan? Review(params SettingChoice[] choices) =>
        SettingChanges.Plan(Following(), Fields, ToDebug with { Choices = choices });

    [Fact]
    public void Creating_a_shared_setting_with_the_current_value_updates_no_service()
    {
        var catalog = new SettingCatalog(0, []);
        Check(SettingChanges.Plan(catalog, Fields, Create) is { Changed: true, Updates.Length: 0, Impact.Length: 2 });
        Check(catalog.Sources.Length == 0);
    }

    [Fact]
    public void Changing_the_value_updates_every_follower() =>
        Check(Review() is { Updates.Length: 2 } both && both.Updates.Select(u => u.Launch).Distinct().Count() == 1);

    [Fact]
    public void Rejects_invalid_choices()
    {
        Check(Review(Follow, Follow) is null);
        Check(Review(Follow with { Slot = Primary with { Variable = "PASSWORD" } }) is null);
        Check(Review(Follow with { Mode = "Pin", Pin = 99 }) is null);
        Check(Review(Follow with { Override = "extra" }) is null);
        Check(Review(Follow with { Mode = "Override", Override = " " }) is null);
        Check(Review(Follow with { Mode = "Override", Override = "a\nb" }) is null);
    }

    [Fact]
    public void Rejects_stale_conflicting_and_unsupported_edits()
    {
        var catalog = Following();
        Check(SettingChanges.Plan(catalog, Fields, ToDebug with { Revision = 0 }) is null);
        Check(SettingChanges.Plan(catalog, Fields, ToDebug with { Name = "OTHER", Choices = [Follow] }) is null);
        Check(SettingChanges.Plan(catalog, [First with { Supported = false }, Fields[1]], ToDebug) is null);
    }

    [Fact]
    public void Saving_the_same_value_changes_nothing() =>
        Check(SettingChanges.Plan(Following(), Fields, ToDebug with { Value = "info" }) is { Changed: false, Updates.Length: 0 });

    [Fact]
    public void Pinned_and_overridden_fields_ignore_a_new_value_until_reset()
    {
        var catalog = PinnedAndOverridden();
        SettingPlan? ToTrace(params SettingChoice[] choices) =>
            SettingChanges.Plan(catalog, Fields, Create with { Revision = 2, Value = "trace", Choices = choices });
        Check(ToTrace() is { Updates.Length: 0, Changed: true });
        Check(ToTrace(new SettingChoice(Primary, "Reset")) is { Updates: [{ Before: "info", After: "trace" }] });
        Check(ToTrace(new SettingChoice(Secondary, "Saved")) is { Updates: [{ Before: "warn", After: "info" }] });
        Check(catalog.Sources.Single().Values.SequenceEqual(["info", "debug"]));
    }

    [Fact]
    public void Connection_host_accepts_only_the_verified_server_name()
    {
        var catalog = PinnedAndOverridden();
        var server = Guid.NewGuid();
        var endpoint = new ConnectionEndpoint(server, "shared", new(catalog.Revision, []), [First with { Default = "shared" }]);
        var edit = new SettingEdit(catalog.Revision, "HOST", "shared", false, [Follow], server);
        var plan = endpoint.Review(catalog, edit)!;
        Check(plan.Catalog.Sources == catalog.Sources && plan.Catalog.Suggested == catalog.Suggested);
        Check(plan.Catalog.Connections![server].Resolve(Follow) == "shared" && catalog.Connections is null);
        Check(endpoint.Review(catalog, edit with { Server = Guid.NewGuid() }) is null);
        Check(endpoint.Review(catalog, edit with { Value = "unverified" }) is null);
        Check(endpoint.Review(catalog, edit with { Choices = [new(Primary, "Override", Override: "unverified")] }) is null);
        Check(endpoint.Review(catalog, edit with { Suggested = true }) is null);
    }
}
