using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// This contract carries reference identities. Material travels only on a write to the protected store.
public sealed record SecretRecipient(DefinitionReference Definition, string Service, string Variable);
public sealed record SecretGrant(Guid Id, SecretRecipient Recipient, bool Revoked = false);
public sealed record SecretRevision(int Number, Guid Reference, bool Revoked = false, bool IssuerRevoked = false, bool RestartPending = false);
public sealed record SharedSecret(Guid Id, string Name, int Current, SecretRevision[] Versions, SecretGrant[] Grants)
{
    public SecretRevision? Active(int number) => Versions.SingleOrDefault(v => v.Number == number && !v.Revoked);
    public bool Invalidated(SecretLink link) => link.Source == Id &&
        Versions.Any(v => v.Number == link.Version && v.Reference == link.Reference && v.IssuerRevoked);

    public bool Permits(SecretLink link, DefinitionReference? definition) =>
        definition is not null && link.Source == Id && link.SourceName == Name && Active(link.Version)?.Reference == link.Reference &&
        Grants.Any(g => g.Id == link.Grant && !g.Revoked && g.Recipient == new SecretRecipient(definition, link.Service, link.Variable));

    // The old link identifies the recipient. Authorization is checked against the new revision.
    public SecretLink ForRelease(SecretLink link, SecretRelease? release) =>
        release?.Source == Id && link.Source == Id && (!link.Pinned || Invalidated(link)) &&
        Active(release.Version) is { } next ? link with { Version = next.Number, Reference = next.Reference } : link;
}
public sealed record SecretLink(string Service, string Variable, Guid Source, Guid Grant, int Version, Guid Reference, bool Pinned, string SourceName);
public sealed record SecretSnapshot(SharedSecret[] Sources, SettingSnapshot Settings);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SecretCommand(int Revision, string Action, Guid? Source = null, string? Name = null, string? Value = null,
    SecretRecipient? Recipient = null, Guid? Grant = null, int? Version = null);
public sealed record SecretRelease(Guid Source, int Version);
public sealed record SecretImpact(SettingSlot Slot, string ApplicationName, Guid Launch, string Digest,
    int Before, int After, string Mode, string? Blocker, bool ForwardOnly);
public sealed record SecretPlan(SecretRelease Release, SecretImpact[] Impact)
{
    public bool Blocked => Impact.Any(i => i.Blocker is not null);

    public static SecretPlan? Review(SharedSecret source, ApplicationReceipt[] deployments)
    {
        if (source.Versions.LastOrDefault() is not { Revoked:false } next || next.Number <= source.Current) return null;
        var release = new SecretRelease(source.Id, next.Number);
        var rows = new List<SecretImpact>();
        foreach (var receipt in deployments.OrderBy(a => a.Application.Name, StringComparer.Ordinal))
        {
            var app = receipt.Application;
            foreach (var link in app.SecretLinks?.Where(l => l.Source == source.Id) ?? [])
            {
                var member = app.Members.Single(m => m.Service == link.Service);
                var invalid = source.Invalidated(link);
                var after = source.ForRelease(link, release);
                var reason = !(invalid || source.Permits(link, app.Definition)) || !source.Permits(after, app.Definition)
                    ? "Access is no longer available. Review the binding." :
                    after != link && (receipt.Phase != "Active" || !SettingChanges.Supports(app, member))
                        ? "Automatic replacement requires a stateless HTTP service with readiness and no dependents." : null;
                rows.Add(new(new(app.Id, link.Service, link.Variable), app.Name, member.Launch.Id, member.Launch.Source!.Digest,
                    link.Version, after.Version, link.Pinned ? "Pin" : "Follow", reason, invalid));
            }
        }
        return new(release, [..rows]);
    }

    public SettingUpdate[] Updates() => Impact.Where(i => i.Before != i.After).Select(i =>
        new SettingUpdate(i.Slot, i.Launch, "", "")).ToArray();
}
