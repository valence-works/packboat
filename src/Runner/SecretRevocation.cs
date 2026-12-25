using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    private static bool Invalidated(SettingStore store, SecretLink link) =>
        store.Sources?.Any(s => s.Invalidated(link)) == true;

    private static bool Invalidated(SettingStore store, IEnumerable<SecretLink>? links, string service) =>
        links?.Any(l => l.Service == service && Invalidated(store, l)) == true;

    // Serialize the last authorization check and Docker create/start with reports from the owner.
    // Pulling an image and waiting for readiness must never delay an incident report.
    private sealed class Admission(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private async Task<Admission> DeliveryAsync(Guid org, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        return new(gate);
    }

    // Called with the environment admission lock. Persist the denial before touching Docker.
    // A crash or Docker failure leaves a visible, retryable restart guard.
    private async Task<IResult> ReportRevocationAsync(Guid org, SettingStore store, SharedSecret source,
        SecretRevision target, CancellationToken ct)
    {
        var revision = store.Catalog.Revision + 1;
        SharedSecret Record(bool pending)
        {
            var updated = source with { Versions = source.Versions.Select(v => v.Number == target.Number
                ? v with { IssuerRevoked = true, Revoked = true, RestartPending = pending } : v).ToArray() };
            SaveSettings(SettingsFile(org), store with { Catalog = store.Catalog with { Revision = revision },
                Sources = store.Sources!.Select(s => s.Id == source.Id ? updated : s).ToArray() });
            return updated;
        }

        var denied = Record(true);
        var launches = new Dictionary<Guid, BerthLaunch>();
        void Include(BerthLaunch launch, SecretLink[]? links)
        {
            if (links?.Any(l => l.Service == launch.Source?.Container?.ServiceName && l.Source == source.Id &&
                l.Version == target.Number && l.Reference == target.Reference) == true)
                launches[launch.Id] = launch;
        }
        foreach (var receipt in Groups(org))
            foreach (var member in receipt.Application.Members)
                Include(member.Launch, receipt.Application.SecretLinks);
        if (SettingsPending(org))
        {
            var journal = PortalJson.Decode<SettingJournal>(File.ReadAllText(JournalFile(org)));
            foreach (var step in journal.Steps)
            {
                var app = Receipt(ReceiptFile(org, step.Application)).Application;
                Include(step.Previous.Launch, step.PreviousLinks ?? app.SecretLinks);
                Include(step.Candidate.Launch, CandidateLinks(step, app, store, journal.Release));
            }
        }
        try
        {
            foreach (var launch in launches.Values)
            {
                if (launch.Source!.Container!.Restart == "no") continue;
                var berth = Get(org, Guid.Empty, launch.Source.Container.ServiceName);
                var run = new BerthRun(launch, launch.Source.Image + "@" + launch.Source.Digest, "Checking",
                    ContainerName: berth.Name(launch));
                if (await InspectAsync(berth, run, ct) is not { ContainerId: { } id }) continue;
                await DockerCli.RequireAsync(["container", "update", "--restart=no", id], "Could not disable automatic restart.", ct);
            }
        }
        catch (InvalidOperationException)
        {
            logger.LogWarning("Credential blocked. Docker restart protection needs another attempt in {Environment}.", environmentId);
            return Results.Ok(denied);
        }
        return Results.Ok(Record(false));
    }

    private static SecretLink[]? CandidateLinks(Replacement step, ContainerApplication app, SettingStore store,
        SecretRelease? release)
    {
        if (step.NextLinks is not null) return step.NextLinks;
        if (release is null || app.SecretLinks is null) return app.SecretLinks;
        // A pre-upgrade journal could rotate followers only.
        var revision = store.Sources!.Single(s => s.Id == release.Source).Versions.Single(v => v.Number == release.Version);
        return app.SecretLinks.Select(l => !l.Pinned && l.Source == release.Source &&
            l.Service == step.Candidate.Launch.Source!.Container!.ServiceName
            ? l with { Version = revision.Number, Reference = revision.Reference } : l).ToArray();
    }
}
