using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

public static class Seed
{
    public const string BaseImage = "ghcr.io/valence-works/cshells-host@sha256:21a1a74aed5171122f83b747617e46188188bca6cafaa25d1c60b3310ba2d306";
    public const string ShellSettings = """
        {"CShells":{"Shells":{"demo":{"Configuration":{"WebRouting":{"Path":"demo"}},"Features":{"Hello":true}}}}}
        """;

    private static readonly (string Slug, string Name, Guid Org, Guid Project, string Subject)[] Organizations =
    [
        ("acme", "Acme Engineering", Guid.Parse("11111111-1111-4111-8111-111111111111"),
            Guid.Parse("11111111-1111-4111-8111-111111111112"), "11111111-1111-4111-8111-111111111113"),
        ("contoso", "Contoso Engineering", Guid.Parse("22222222-2222-4222-8222-222222222221"),
            Guid.Parse("22222222-2222-4222-8222-222222222222"), "22222222-2222-4222-8222-222222222223")
    ];

    public static ImageProject CreateSampleProject(Guid organizationId, Guid? projectId = null) => new()
    {
        Id = projectId ?? Guid.NewGuid(), OrganizationId = organizationId, Name = "hello-host",
        BaseImage = BaseImage, ShellSettings = ShellSettings
    };

    public static async Task InitializeAsync(PortalDb db, string issuer)
    {
        foreach (var (slug, name, org, project, subject) in Organizations)
        {
            if (!await db.Organizations.AnyAsync(x => x.Id == org))
            {
                db.Organizations.Add(new Organization { Id = org, Name = name, Slug = slug });
                db.Projects.Add(CreateSampleProject(org, project));
            }
            if (!await db.Memberships.AnyAsync(x => x.OrganizationId == org && x.Issuer == issuer && x.Subject == subject))
                db.Memberships.Add(new Membership { OrganizationId = org, Issuer = issuer, Subject = subject }.Give([BuiltInRole.Developer]));
        }
        await db.SaveChangesAsync();
    }
}
