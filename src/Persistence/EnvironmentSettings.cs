using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// Values here are declared, ordinary settings. Secret names and generated connection inputs
// are excluded when the portal projects each immutable application definition.
public sealed record SettingSlot(Guid Application, string Service, string Variable);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingChoice(SettingSlot Slot, string Mode, int? Pin = null, string? Override = null);
public sealed record SettingSource(string Name, string[] Values, SettingChoice[] Choices)
{
    public string Resolve(SettingChoice choice) => choice.Mode switch
    {
        "Override" => choice.Override!,
        "Pin" => Values[choice.Pin!.Value - 1],
        "Follow" => Values[^1],
        _ => throw new InvalidDataException("Unknown source selection.")
    };
}
public sealed record SettingCatalog(int Revision, SettingSource[] Sources, string? Suggested = null,
    Dictionary<Guid,SettingSource>? Connections = null);
public sealed record SettingSnapshot(SettingCatalog Catalog, ApplicationReceipt[] Deployments, SettingOutcome? Outcome);
public sealed record SettingUpdate(SettingSlot Slot, Guid Launch, string Before, string After);
public sealed record SettingStamp(Guid Application, Guid Revision);
public sealed record SettingChange(Guid Environment, string Engine, int Previous, Guid? LastOperation, SettingCatalog Catalog,
    SettingStamp[] Deployments, SettingUpdate[] Updates, SecretRelease? Release = null, SettingEdit? Connection = null,
    RolloutApproval? Approval = null);
public sealed record RolloutApproval(Guid Membership, int Generation, int Revision, DockerPlacement Destination);
public sealed record RolloutCheck(Guid Request, Guid Organization, Guid Operation, RolloutApproval Approval);
public sealed record RolloutAnswer(RolloutCheck Check, bool Allowed);
public sealed record RolloutEvent(DateTime At, Guid Owner, string Service, string Action);
public sealed record SettingOutcome(Guid Operation, string Status, string Message, bool ForwardOnly = false,
    RolloutEvent[]? History = null);
public sealed record RecoveryService(string Application, string Service, string Previous, string Candidate,
    string Running, string Action, string Digest, string? PreviousId, string? CandidateId, string? Readiness);
public sealed record RecoveryReview(Guid Operation, int Revision, bool Committed, RecoveryService[] Services,
    SettingStamp[] Deployments, RolloutEvent[] History);
public sealed record SettingRecovery(RecoveryReview Review, RolloutApproval Approval);
public sealed record SettingField(SettingSlot Slot, string ApplicationName, string Default, Guid Launch,
    string Digest, bool Supported, Guid? Allocation = null, string? Role = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingEdit(int Revision, string Name, string Value, bool Suggested, SettingChoice[] Choices, Guid? Server = null);
public sealed record SettingImpact(SettingSlot Slot, string ApplicationName, string Before, string After,
    string Mode, int? Version, string Digest);
public sealed record SettingPlan(SettingCatalog Catalog, SettingImpact[] Impact, SettingUpdate[] Updates, bool Changed);

public static class SettingChanges
{
    public static bool Valid(string? value) => value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(value);

    public static SettingStamp[] Stamps(IEnumerable<ApplicationReceipt> apps) => apps.OrderBy(r=>r.Application.Id)
        .Select(r=>new SettingStamp(r.Application.Id,r.Application.Revision)).ToArray();

    public static bool Supports(ContainerApplication app, ApplicationMember member) =>
        member.Owned && member.ResourceKind is null && member.ReadinessPath is not null &&
        member.Launch.Source?.Container?.Volume is null && !app.Members.Any(m =>
            m.Launch.Source?.Container?.Dependency?.All().Any(d=>d.LaunchId==member.Launch.Id)==true);

    public static SettingChoice? Normalize(SettingChoice choice, int revisions) => choice switch
    {
        { Mode:"Follow" or "Reset", Pin:null, Override:null } => choice with { Mode="Follow" },
        { Mode:"Pin", Pin:>0, Override:null } when choice.Pin <= revisions => choice,
        { Mode:"Override", Pin:null } when Valid(choice.Override) => choice,
        _ => null
    };

    // Sources are opt-in. A matching variable name or a change to the suggested source never subscribes a service.
    public static SettingPlan? Plan(SettingCatalog catalog, SettingField[] fields, SettingEdit edit)
    {
        if (edit.Revision != catalog.Revision || !ContainerSettings.ValidKey(edit.Name) || !Valid(edit.Value) ||
            edit.Choices is not { Length: <= 256 }) return null;
        var source = catalog.Sources.SingleOrDefault(s => s.Name == edit.Name) ?? new(edit.Name, [], []);
        string[] versions = source.Values.LastOrDefault() == edit.Value ? source.Values : [..source.Values, edit.Value];
        var index = fields.ToDictionary(f => f.Slot);
        var choices = source.Choices.ToDictionary(s => s.Slot);
        var others = catalog.Sources.Where(s => s.Name != edit.Name).ToArray();
        var taken = others.SelectMany(s => s.Choices).Select(c => c.Slot).ToHashSet();
        var seen = new HashSet<SettingSlot>();
        foreach (var choice in edit.Choices)
        {
            if (choice?.Slot is not { } slot || !seen.Add(slot) || !index.TryGetValue(slot, out var field) ||
                !field.Supported || taken.Contains(slot)) return null;
            if (choice is { Mode:"Saved", Override:null, Pin:null }) choices.Remove(slot);
            else if (Normalize(choice, versions.Length) is { } next) choices[slot] = next;
            else return null;
        }
        var nextSource = new SettingSource(source.Name, versions, choices.Values.OrderBy(c => c.Slot.Application)
            .ThenBy(c => c.Slot.Service, StringComparer.Ordinal).ThenBy(c => c.Slot.Variable, StringComparer.Ordinal).ToArray());
        var suggested = edit.Suggested ? edit.Name : catalog.Suggested == edit.Name ? null : catalog.Suggested;
        var changed = versions.Length != source.Values.Length || !source.Choices.SequenceEqual(nextSource.Choices) ||
            suggested != catalog.Suggested;
        var result = changed ? new SettingCatalog(catalog.Revision + 1,
            [..others.Append(nextSource).OrderBy(s => s.Name, StringComparer.Ordinal)], suggested, catalog.Connections) : catalog;
        var impact = new List<SettingImpact>();
        var updates = new List<SettingUpdate>();
        foreach (var slot in source.Choices.Select(c => c.Slot).Union(choices.Keys))
        {
            if (!index.TryGetValue(slot, out var field) || !field.Supported) return null;
            var before = source.Choices.SingleOrDefault(c => c.Slot == slot) is { } old ? source.Resolve(old) : field.Default;
            var next = choices.GetValueOrDefault(slot);
            var after = next is null ? field.Default : nextSource.Resolve(next);
            impact.Add(new(slot, field.ApplicationName, before, after, next?.Mode ?? "Saved",
                next?.Mode == "Follow" ? versions.Length : next?.Pin, field.Digest));
            if (before != after) updates.Add(new(slot, field.Launch, before, after));
        }
        return new(result, impact.OrderBy(i => i.ApplicationName, StringComparer.Ordinal).ToArray(),
            updates.OrderBy(u => index[u.Slot].ApplicationName, StringComparer.Ordinal).ThenBy(u => u.Slot.Service, StringComparer.Ordinal).ToArray(), changed);
    }
}
