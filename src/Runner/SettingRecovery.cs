using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    private static string Service(Replacement step) => step.Previous.Launch.Source!.Container!.ServiceName!;

    private async Task<IResult> ReviewRecoveryAsync(Guid org, CancellationToken ct)
    {
        using var admission = await DeliveryAsync(org, ct);
        if (!SettingsPending(org) || changingSettings) return Results.NotFound();
        var journal = PortalJson.Decode<SettingJournal>(File.ReadAllText(JournalFile(org)));
        return Results.Ok(await RecoveryStateAsync(org, journal, ct));
    }

    private async Task<RecoveryReview> RecoveryStateAsync(Guid org, SettingJournal journal, CancellationToken ct)
    {
        var store = Store(org);
        var committed = store.Last is { Status:"Applied" } && store.Last.Operation == journal.Operation;
        var services = new List<RecoveryService>();
        foreach (var step in journal.Steps)
        {
            var app = Receipt(ReceiptFile(org, step.Application)).Application;
            var service = Service(step);
            var berth = Get(org, Guid.Empty, service);
            var previous = await InspectAsync(berth, step.Previous, ct);
            var candidate = await InspectAsync(berth, step.Candidate, ct);
            var keep = committed ? candidate : previous;
            if (keep is null || !AllowsGrants(org, app, Grants(org))) throw new InvalidOperationException();
            var links = committed ? CandidateLinks(step, app, store, journal.Release) : step.PreviousLinks ?? app.SecretLinks;
            var invalid = Invalidated(store, links, service);
            var action = invalid ? "Keep restart blocked. Review a new credential."
                : committed ? "Keep the approved replacement and remove the previous container."
                : previous?.Status == "Running" ? "Keep the previous container." : "Restart the previous container.";
            if (!committed && candidate is not null) action += " Remove the replacement.";
            var running = (previous?.Status == "Running", candidate?.Status == "Running") switch
            {
                (true, true) => "Both containers running",
                (true, false) => step.Before ?? "Previous version",
                (false, true) => step.After ?? "Replacement version",
                _ => "No running container"
            };
            var member = app.Members.Single(m => m.Service == service);
            var active = candidate?.Status == "Running" ? candidate : previous;
            var readiness = active?.Status == "Running" ? await ObserveHttpAsync(member, active.HostPort, ct) : null;
            services.Add(new(app.Name, service, previous?.Status ?? "Absent", candidate?.Status ?? "Absent",
                running, action, step.Previous.Launch.Source!.Digest, previous?.ContainerId, candidate?.ContainerId, readiness));
        }
        return new(journal.Operation, store.Catalog.Revision, committed, [.. services],
            SettingChanges.Stamps(Groups(org)), journal.History ?? []);
    }

    // Before the commit, the original application receipts must still match. During cleanup a
    // service can already carry this operation's revision, but only with its expected launch.
    private void CheckDeployments(Guid org, SettingJournal journal, bool committed)
    {
        if (journal.Deployments is null) return; // Pre-upgrade journals require a fresh live review.
        var apps = Groups(org).ToArray();
        if (apps.Length != journal.Deployments.Length) throw new InvalidOperationException();
        foreach (var stamp in journal.Deployments)
        {
            var app = apps.Single(a => a.Application.Id == stamp.Application).Application;
            if (app.Revision == stamp.Revision) continue;
            var steps = journal.Steps.Where(s => s.Application == app.Id).ToArray();
            if (!committed || app.Revision != journal.Operation || steps.Length == 0 ||
                !steps.Any(step => app.Members.Any(m => m.Launch == step.Candidate.Launch)) ||
                steps.Any(step => !app.Members.Any(m => m.Launch == step.Previous.Launch || m.Launch == step.Candidate.Launch)))
                throw new InvalidOperationException();
        }
    }
}
