using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    public async Task<IResult> ReviewDefinitionAsync(Guid org, DeployableDefinition version, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        var saved = version.Saved;
        var sources = await SourcesAsync(org, runner, db, config, ct);
        SecretLink[]? links = null;
        if (input.Secrets?.Any(i => i?.Grant is not null) == true)
        {
            if (placement is not { FirstUse:false } || input.Secrets.Any(s => s is null)) return Invalid("Select a connected Docker environment.");
            var snapshot = await runner.ReadAsync<SecretSnapshot>(org, Slot, Prefix + "secrets", ct);
            if (snapshot is null) return Changed();
            var resolved = new List<SecretLink>();
            var entries = new List<SecretInput>();
            foreach (var secret in input.Secrets)
            {
                if (secret.Grant is not { } grant) { entries.Add(secret); continue; }
                var recipient = new SecretRecipient(saved.Reference, secret.Service, secret.Name);
                var source = snapshot.Sources.SingleOrDefault(s => s.Grants.Any(g => g.Id == grant && !g.Revoked && g.Recipient == recipient));
                if (source is null || !string.IsNullOrEmpty(secret.Value) || secret.Pin > source.Current ||
                    source.Active(secret.Pin ?? source.Current) is not { } revision)
                    return Invalid("Select an active grant and released revision for this version, service, input and environment.");
                resolved.Add(new(secret.Service, secret.Name, source.Id, grant, revision.Number, revision.Reference, secret.Pin.HasValue, source.Name));
                entries.Add(new(secret.Service, secret.Name, revision.Reference.ToString("N")));
            }
            links = [..resolved];
            input = input with { Secrets = [..entries] };
        }
        var draft = DefinitionInputs.Bind(saved.Definition, input, sources, out var error);
        if (draft is null) return Invalid(error!);
        var choices = new Dictionary<string, DatabaseGrant>();
        if (input.Resources.Any(r => r.ReadOnly?.Length > 0))
        {
            var grants = await runner.ReadAsync<DatabaseGrant[]>(org, Slot, Prefix + "applications/grants", ct) ?? [];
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
        return await ReviewCoreAsync(org, draft, http, ct, version, choices, links);
    }
}
