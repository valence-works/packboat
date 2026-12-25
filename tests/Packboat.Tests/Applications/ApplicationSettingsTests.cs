using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ApplicationSettingsTests
{
    private static readonly ImageIdentity Image = new("docker.io", "team/api", "sha256:" + new string('c', 64));
    private static readonly ApplicationDefinition Definition = new("Shop", [new("api", Image,
        [new("CURRENCY", false, "EUR"), new("MERCHANT", false), new("NOTE", false, ""), new("API_KEY", true)])], [], []);

    private static ApplicationSettings Values(params (string Name, string Value)[] rows) =>
        new([.. rows.Select(r => new SettingValue("api", r.Name, r.Value))]);
    private static string? Validate(ApplicationSettings next, ApplicationSettings? previous = null) =>
        next.Validate(Definition, previous ?? ApplicationSettings.Empty);

    [Fact]
    public void Keeps_a_setting_without_a_default_apart_from_an_empty_one()
    {
        Check(Definition.Validate() is null);
        var settings = PortalJson.Decode<ApplicationDefinition>(PortalJson.Encode(Definition)).Services[0].Settings;
        Check(settings.Select(s => s.Value).SequenceEqual(["EUR", null, "", null]));
    }

    [Fact]
    public void Reports_a_missing_value_instead_of_falling_back()
    {
        var defaults = ApplicationSettings.Empty.Resolve(Definition);
        Check(defaults.Missing is ["api · MERCHANT"] && defaults.Values.All(v => !v.FromEnvironment));
    }

    [Fact]
    public void Resolves_environment_values_over_defaults()
    {
        var production = Values(("MERCHANT", "live-9002"), ("CURRENCY", ""));
        Check(Validate(production) is null);
        var resolved = production.Resolve(Definition);
        Check(resolved.Missing.Length == 0 && resolved.Definition.Validate() is null);
        Check(resolved.Definition.Services[0].Settings.Select(s => s.Value).SequenceEqual(["", "live-9002", "", null]));
        Check(!resolved.Values.Single(v => v.Name == "NOTE").FromEnvironment);
        Check(resolved.Values.Single(v => v.Name == "CURRENCY").FromEnvironment);
    }

    [Fact]
    public void Leaves_secrets_out_of_the_resolved_values() =>
        Check(Values(("MERCHANT", "live-9002")).Resolve(Definition).Values.All(v => v.Name != "API_KEY"));

    [Fact]
    public void Rejects_names_the_application_does_not_have()
    {
        Check(Validate(Values(("MERCHAND", "typo"))) is not null);
        Check(Validate(new([new("web", "MERCHANT", "x")])) is not null);
    }

    [Fact]
    public void Rejects_a_value_for_a_secret() => Check(Validate(Values(("API_KEY", "leak"))) is not null);

    [Fact]
    public void Rejects_repeated_and_malformed_values()
    {
        Check(Validate(Values(("MERCHANT", "a"), ("MERCHANT", "b"))) is not null);
        Check(Validate(Values(("MERCHANT", "two\nlines"))) is not null);
        Check(Validate(Values(("MERCHANT", new string('x', 2049)))) is not null);
        Check(Validate(new([null!])) is not null);
    }

    // An older application version may still need a name that the newest one dropped.
    [Fact]
    public void Keeps_but_never_changes_a_value_the_newest_version_dropped()
    {
        var old = Values(("REGION", "eu"));
        Check(Validate(old, old) is null);
        Check(Validate(Values(("REGION", "us")), old) is not null);
        Check(old.Resolve(Definition).Values.All(v => v.Name != "REGION"));
    }
}
