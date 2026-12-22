using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// This contract carries reference identities. Material travels only on a write to the protected store.
public sealed record SecretRecipient(DefinitionReference Definition, string Service, string Variable);
public sealed record SecretGrant(Guid Id, SecretRecipient Recipient, bool Revoked = false);
public sealed record SecretRevision(int Number, Guid Reference, bool Revoked = false);
public sealed record SharedSecret(Guid Id, string Name, int Current, SecretRevision[] Versions, SecretGrant[] Grants)
{
    public SecretRevision? Active(int number) => Versions.SingleOrDefault(v => v.Number == number && !v.Revoked);
    public bool Permits(SecretLink link, DefinitionReference? definition) =>
        definition is not null && link.Source == Id && link.SourceName == Name && Active(link.Version)?.Reference == link.Reference &&
        Grants.Any(g => g.Id == link.Grant && !g.Revoked && g.Recipient == new SecretRecipient(definition, link.Service, link.Variable));
}
public sealed record SecretLink(string Service, string Variable, Guid Source, Guid Grant, int Version, Guid Reference, bool Pinned, string SourceName);
public sealed record SecretSnapshot(SharedSecret[] Sources, SettingSnapshot Settings);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SecretCommand(int Revision, string Action, Guid? Source = null, string? Name = null, string? Value = null,
    SecretRecipient? Recipient = null, Guid? Grant = null, int? Version = null);
public sealed record SecretRelease(Guid Source, int Version);
public sealed record SecretImpact(SettingSlot Slot, string ApplicationName, Guid Launch, string Digest,
    int Before, int After, string Mode, string? Blocker);
public sealed record SecretPlan(SecretRelease Release, SecretImpact[] Impact)
{
    public bool Blocked => Impact.Any(i => i.Blocker is not null);

    public static SecretPlan? Review(SharedSecret source, ApplicationReceipt[] deployments)
    {
        if (source.Versions.LastOrDefault() is not { Revoked:false } next || next.Number <= source.Current) return null;
        var rows = new List<SecretImpact>();
        foreach (var receipt in deployments.OrderBy(a => a.Application.Name, StringComparer.Ordinal))
        {
            var app = receipt.Application;
            foreach (var link in app.SecretLinks?.Where(l => l.Source == source.Id) ?? [])
            {
                var member = app.Members.Single(m => m.Service == link.Service);
                var reason = !source.Permits(link, app.Definition) ? "Access is no longer available. Review the binding." :
                    !link.Pinned && (receipt.Phase != "Active" || !SettingChanges.Supports(app, member))
                        ? "Automatic replacement requires a running stateless HTTP service with readiness and no dependents." : null;
                rows.Add(new(new(app.Id, link.Service, link.Variable), app.Name, member.Launch.Id, member.Launch.Source!.Digest,
                    link.Version, link.Pinned ? link.Version : next.Number, link.Pinned ? "Pin" : "Follow", reason));
            }
        }
        return new(new(source.Id, next.Number), [..rows]);
    }

    public SettingUpdate[] Updates() => Impact.Where(i => i.Before != i.After).Select(i =>
        new SettingUpdate(i.Slot, i.Launch, "", "")).ToArray();
}
