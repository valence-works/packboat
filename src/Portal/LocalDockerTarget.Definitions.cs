using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    public async Task<IResult> ReviewDefinitionAsync(Guid org, SavedDefinition saved, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        var sources = await SourcesAsync(org, runner, db, config, ct);
        var draft = DefinitionInputs.Bind(saved.Definition, input, sources, out var error);
        if (draft is null) return Invalid(error!);
        if (placement is not null && input.Resources.Any(r => r.ExistingId is not null || r.ReadOnly?.Length > 0))
            return Invalid("Select a dedicated server in this environment. Local resources and grants stay in Local.");
        var choices = new Dictionary<string, DatabaseGrant>();
        if (input.Resources.Any(r => r.ReadOnly?.Length > 0))
        {
            var grants = await runner.ReadAsync<DatabaseGrant[]>(org, Slot, "applications/grants", ct) ?? [];
            var recipients = GrantRecipient.From(saved).ToArray();
            foreach (var slot in input.Resources)
            foreach (var choice in slot.ReadOnly ?? [])
            {
                if (choice is null || string.IsNullOrEmpty(choice.Consumer) ||
                    grants.SingleOrDefault(g => g.Id == choice.GrantId) is not { State:"Active" } grant ||
                    slot.ExistingId != grant.Allocation.ServerLaunch || grant.Recipient.Requirement != slot.Requirement ||
                    grant.Recipient.Consumer != choice.Consumer || !recipients.Contains(grant.Recipient) ||
                    !choices.TryAdd(choice.Consumer, grant))
                    return Invalid("Select an active read-only grant for this exact version, service, requirement and server.");
            }
        }
        return await ReviewCoreAsync(org, draft, http, ct, saved.Reference, choices);
    }
}
