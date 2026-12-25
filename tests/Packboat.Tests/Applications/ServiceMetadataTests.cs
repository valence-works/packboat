using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ServiceMetadataTests
{
    private static readonly ImageIdentity Pin = new("docker.io", "team/example", "sha256:" + new string('c', 64));
    private static readonly DeclaredSetting Secret = new("DB_PASSWORD", "Access", "string", Required: true, Secret: true);
    private static readonly DeclaredSetting Enabled = new("ENABLED", "Enabled", "boolean", Default: "true");
    private static readonly DeclaredSetting Count = new("COUNT", "Count", "integer", Default: "0");
    private static readonly ComposerCatalog.Image Image = new("Example", "example", Pin.Registry, Pin.Repository, Pin.Digest,
        [], [], Settings: [Secret, Enabled, Count]);
    private static readonly ComposerCatalog.LaunchProfile Small = new("Small", new() { ["COUNT"] = "2" });
    private static readonly ComposerCatalog.Listing Listing = new("1.0.0", "Private service", [Small]);

    [Fact]
    public void Describes_a_valid_image() =>
        Check(Image.Error() is null && Image.Describe(true) is { Origin: "Workspace descriptor", Settings.Length: 3 });

    [Fact]
    public void Fingerprint_changes_with_the_listing_and_settings()
    {
        var listed = Image with { Gallery = Listing };
        Check(listed.Error() is null && listed.Fingerprint() != Image.Fingerprint());
        Check((listed with { Gallery = Listing with { Version = "1.0.1" } }).Fingerprint() != listed.Fingerprint());
        Check(Image.Fingerprint() != (Image with { Settings = [Count] }).Fingerprint());
    }

    [Fact]
    public void Rejects_invalid_gallery_listings()
    {
        foreach (var bad in new ComposerCatalog.Listing[]
        {
            Listing with { Profiles = [] }, Listing with { Profiles = [Small, Small] },
            Listing with { Profiles = [Small with { Values = new() { ["DB_PASSWORD"] = "leak" } }] },
            Listing with { Profiles = [Small with { Values = new() { ["COUNT"] = "NaN" } }] },
            Listing with { Profiles = [Small with { Include = ["example"] }] },
            Listing with { PasswordInputs = new() { ["UNDECLARED"] = "DB_PASSWORD" } }
        }) Check((Image with { Gallery = bad }).Error() is not null, bad.ToString());
    }

    [Fact]
    public void Rejects_invalid_setting_declarations()
    {
        Check(!(Secret with { Default = "leak" }).Valid() && !(Secret with { Type = "integer" }).Valid());
        Check((Image with { Settings = [Secret, Secret] }).Error() is not null);
        Check((Image with { Settings = [Enabled with { Default = "yes" }] }).Error() is not null);
    }

    [Fact]
    public void Accepts_only_values_of_the_declared_type() =>
        Check(!Count.Accepts("1.2") && !Count.Accepts("2147483648") && Count.Accepts("0") && Enabled.Accepts("false"));

    [Fact]
    public void Checks_settings_against_the_declaration()
    {
        var catalog = new ComposerCatalog("revision", [Image], 0);
        Check(catalog.CheckSettings(Pin, []) is not null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, false, "leak")]) is not null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true)]) is null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true), new(Enabled.Name, false, "false"), new(Count.Name, false, "0")]) is null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true), new(Enabled.Name, false, "yes")]) is not null);
    }

    [Fact]
    public void Leaves_settings_of_an_unknown_image_to_the_user() =>
        Check(new ComposerCatalog("revision", [Image], 0)
            .CheckSettings(Pin with { Repository = "unknown" }, [new("MANUAL", false, "literal")]) is null);
}
