using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class SharedSecretTests
{
    private static readonly DefinitionReference Saved = new(Guid.NewGuid(), 1);
    private static readonly SecretGrant Grant = new(Guid.NewGuid(), new(Saved, "worker", "AUTH"));
    private static readonly SharedSecret Source = new(Guid.NewGuid(), "AUTH_KEY", 1,
        [new(1, Guid.NewGuid()), new(2, Guid.NewGuid())], [Grant]);
    private static readonly SecretLink Use = new("worker", "AUTH", Source.Id, Grant.Id, 1, Source.Versions[0].Reference, false, Source.Name);
    private static readonly SecretLink Pin = Use with { Pinned = true };
    private static readonly SecretRelease Release = new(Source.Id, 2);

    /// <summary>The first version was revoked, here and at its issuer.</summary>
    private static readonly SharedSecret Revoked = Source with
    {
        Versions = [Source.Versions[0] with { Revoked = true, IssuerRevoked = true }, Source.Versions[1]]
    };

    [Fact]
    public void Permits_only_the_exact_granted_use()
    {
        Check(Source.Permits(Use, Saved));
        Check(!Source.Permits(Use with { SourceName = "DIFFERENT" }, Saved));
        Check(!Source.Permits(Use, Saved with { Version = 2 }));
        Check(!Source.Permits(Use with { Service = "other" }, Saved));
        Check(!Source.Permits(Use with { Variable = "OTHER" }, Saved));
        Check(!Source.Permits(Use with { Reference = Guid.NewGuid() }, Saved));
    }

    [Fact]
    public void Denies_a_revoked_grant_or_version()
    {
        Check(!(Source with { Grants = [Grant with { Revoked = true }] }).Permits(Use, Saved));
        Check(!(Source with { Versions = [Source.Versions[0] with { Revoked = true }] }).Permits(Use, Saved));
        Check(!Revoked.Permits(Pin, Saved));
    }

    [Fact]
    public void Keeps_a_pinned_version_unless_it_was_revoked_and_a_release_replaces_it()
    {
        Check(Source.ForRelease(Pin, Release) == Pin);
        Check(Revoked.ForRelease(Pin, null) == Pin);
        Check(Revoked.ForRelease(Pin, Release with { Source = Guid.NewGuid() }) == Pin);
        var replacement = Revoked.ForRelease(Pin, Release);
        Check(replacement is { Version: 2, Pinned: true } && Revoked.Permits(replacement, Saved));
        Check(!(Revoked with { Grants = [Grant with { Revoked = true }] }).Permits(replacement, Saved));
    }

    [Fact]
    public void Reviews_a_release_only_when_a_newer_version_exists()
    {
        Check(SecretPlan.Review(Source, []) is { Release.Version: 2, Blocked: false });
        Check(SecretPlan.Review(Source with { Current = 2 }, []) is null);
    }
}
