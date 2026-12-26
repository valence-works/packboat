using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    // One atomic catalog per environment is the commit point. The recovery journal contains
    // launch identities, reference handles and progress. Keep old containers for recovery.
    private sealed record SettingStore(SettingCatalog Catalog, SettingOutcome? Last, SharedSecret[]? Sources = null);
    private sealed record Replacement(Guid Application, BerthRun Previous, BerthRun Candidate,
        SecretLink[]? PreviousLinks = null, SecretLink[]? NextLinks = null, string? Before = null, string? After = null);
    private sealed record SettingJournal(Guid Operation, Replacement[] Steps, SecretRelease? Release = null,
        SettingStamp[]? Deployments = null, Guid? Server = null, RolloutEvent[]? History = null);
    private sealed class RolloutPaused : Exception;
    private void ArchiveOutcome(Guid org, SettingOutcome result) =>
        SaveSettings(Path.Combine(RuntimeDirectory(org), "rollouts", result.Operation.ToString("N") + ".json"), result);
    private string SettingsFile(Guid org) => Path.Combine(RuntimeDirectory(org), "settings.json");
    private string JournalFile(Guid org) => SettingsFile(org) + ".pending";
    private bool SettingsPending(Guid org) => environmentId.HasValue && File.Exists(JournalFile(org));
    private volatile bool changingSettings;

    private static void SaveSettings<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", PortalJson.Encode(value));
        File.Move(file + ".tmp", file, true);
    }

    private SettingStore Store(Guid org) => File.Exists(SettingsFile(org))
        ? PortalJson.Decode<SettingStore>(File.ReadAllText(SettingsFile(org))) : new(new(0, []), null);

    private async Task<SettingSnapshot> SettingsAsync(Guid org, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try { return ReadSettings(org, Store(org)); }
        finally { gate.Release(); }
    }

    private SettingSnapshot ReadSettings(Guid org, SettingStore store)
    {
        var outcome = store.Last;
        if (SettingsPending(org))
        {
            var journal = PortalJson.Decode<SettingJournal>(File.ReadAllText(JournalFile(org)));
            var committed = store.Last?.Operation == journal.Operation && store.Last.Status == "Applied";
            var forward = journal.Steps.Any(step =>
            {
                var app = Receipt(ReceiptFile(org, step.Application)).Application;
                var links = committed ? CandidateLinks(step, app, store, journal.Release) : step.PreviousLinks ?? app.SecretLinks;
                return Invalidated(store, links, step.Previous.Launch.Source!.Container!.ServiceName!);
            });
            var paused = journal.History?.LastOrDefault()?.Action == "Approval or target could no longer be verified";
            outcome = changingSettings ? new(journal.Operation, "Applying", "Checking the affected services.", History:journal.History)
                : new(journal.Operation, "Recovery", forward
                    ? "Finish cleanup. Services with revoked credentials will not be restarted. Review a replacement in Shared secrets."
                    : committed ? "The new revision was committed. Finish checking the new services and retiring their predecessors."
                    : paused ? "Approval stopped. A current workspace owner must review the running services."
                    : "The rollout stopped before commit. Review the running services before restoring the previous revision.", forward, journal.History);
        }
        var apps = Groups(org).ToArray();
        var active = apps.Select(a => a.Application.Id).ToHashSet();
        var catalog = store.Catalog with { Sources = store.Catalog.Sources.Select(s => s with
            { Choices = s.Choices.Where(c => active.Contains(c.Slot.Application)).ToArray() }).ToArray() };
        if (catalog.Connections is { } connections)
        {
            var servers = apps.Where(r => r.Application.ResourceOnly).Select(r => r.Application.Members[0].Launch.Id).ToHashSet();
            catalog = catalog with { Connections = connections.Where(p => servers.Contains(p.Key)).ToDictionary(p => p.Key,
                p => p.Value with { Choices = p.Value.Choices.Where(c => active.Contains(c.Slot.Application)).ToArray() }) };
        }
        return new(catalog, apps, outcome);
    }

    private async Task<IResult> BeginSettingsAsync(Guid org, SettingChange? change, SettingRecovery? recovery, RolloutPermissions permits, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (changingSettings || applicationJobs.ContainsKey(org)) return Results.Conflict();
            var actor = change?.Approval ?? recovery?.Approval;
            if (actor is null || actor.Destination.Id != environmentId || actor.Destination.Engine != environmentEngine ||
                actor.Destination.FirstUse || actor.Membership == Guid.Empty) return Results.Conflict();
            SettingJournal journal;
            if (recovery is not null)
            {
                if (!SettingsPending(org)) return Results.Conflict();
                journal = PortalJson.Decode<SettingJournal>(File.ReadAllText(JournalFile(org)));
                if (journal.Operation != recovery.Review.Operation ||
                    PortalJson.Encode(await RecoveryStateAsync(org, journal, ct)) != PortalJson.Encode(recovery.Review))
                    return Results.Conflict();
                journal = journal with { History = [..journal.History ?? [],
                    new(DateTime.UtcNow, actor.Membership, "", "Recovery approved")] };
                SaveSettings(JournalFile(org), journal);
            }
            else
            {
                var store = Store(org);
                var apps = Groups(org).ToArray();
                if (change is null || SettingsPending(org) || change.Environment != environmentId || change.Engine != environmentEngine ||
                    store.Catalog.Revision != change.Previous || store.Last?.Operation != change.LastOperation ||
                    change.Catalog.Revision != change.Previous + 1 || !change.Deployments.SequenceEqual(SettingChanges.Stamps(apps)))
                    return Results.Conflict();
                if (change.Release is { } release &&
                    (store.Sources?.SingleOrDefault(s => s.Id == release.Source) is not { } source ||
                    SecretPlan.Review(source, apps) is not { Blocked:false } plan || plan.Release != release ||
                    !plan.Updates().SequenceEqual(change.Updates) ||
                    secrets.Resolve(org, environmentId!.Value, source.Id, source.Active(release.Version)!) is null))
                    return Results.Conflict();
                if (change.Connection is { } edit)
                {
                    var snapshot = ReadSettings(org, store);
                    if (change.Release is not null || edit.Server is not { } server ||
                        await VerifiedConnectionAsync(org, snapshot, server, ct) is not { } endpoint ||
                        endpoint.Review(snapshot.Catalog, edit) is not { Changed:true } approved ||
                        !approved.Updates.SequenceEqual(change.Updates)) return Results.Conflict();
                    change = change with { Catalog = approved.Catalog };
                }
                var steps = new List<Replacement>();
                foreach (var group in change.Updates.GroupBy(u => (u.Slot.Application, u.Slot.Service)))
                {
                    if (apps.SingleOrDefault(a => a.Application.Id == group.Key.Application) is not { Phase:"Active", Application:var app } ||
                        app.Members.SingleOrDefault(m => m.Service == group.Key.Service) is not { } member ||
                        !AllowsGrants(org, app, Grants(org)) || !SettingChanges.Supports(app, member) || member.Launch.Source?.Container is not { } settings ||
                        group.Any(u => u.Launch != member.Launch.Id || !(change.Release is null ? settings.Variables : settings.Secrets).Split(", ").Contains(u.Slot.Variable)) ||
                        !await AvailableAsync(org, settings.Dependency, ct)) return Results.Conflict();
                    if (ProtectedValues(org, store, app, member.Service, change.Release) is null) return Results.Conflict();
                    var berth = Get(org, Guid.Empty, member.Service);
                    var forward = Invalidated(store, app.SecretLinks, member.Service);
                    if (berth.Active || await ReadAsync(org, Guid.Empty, ct, serviceName:member.Service)
                        is not { ContainerId:not null } current || current.Launch != member.Launch ||
                        current.Status != "Running" && !(forward && current.Status is "Stopped" or "Exited"))
                        return Results.Conflict();
                    var verified = false;
                    await InspectAsync(berth, current, ct, reuseSettings: config =>
                    {
                        var env = config.GetProperty("Env").EnumerateArray().Select(p => p.GetString()).ToHashSet();
                        verified = change.Release is not null || group.All(u => env.Contains(u.Slot.Variable + "=" + u.Before));
                    });
                    if (!verified) return Results.Conflict();
                    var next = current.Launch with { Id = Guid.NewGuid() };
                    var previous = app.SecretLinks?.Where(l => l.Service == member.Service).ToArray();
                    var revised = previous?.Select(l => store.Sources!.Single(s => s.Id == l.Source)
                        .ForRelease(l, change.Release)).ToArray();
                    string Version(SecretLink[]? links, int revision) => change.Release is { } credential &&
                        links?.FirstOrDefault(l => l.Source == credential.Source) is { } link
                        ? $"{link.SourceName} v{link.Version}" : $"Configuration r{revision}";
                    steps.Add(new(app.Id, current, new(next, current.Image, "Creating", ContainerName:berth.Name(next)),
                        previous, revised, Version(previous, change.Previous), Version(revised, change.Catalog.Revision)));
                }
                journal = new(Guid.NewGuid(), [..steps], change.Release, change.Deployments, change.Connection?.Server,
                    [new(DateTime.UtcNow, actor.Membership, "", "Change approved")]);
                if (steps.Count == 0)
                {
                    if (!await permits.AllowedAsync(org, journal.Operation, actor, ct)) return Results.Conflict();
                    var outcome = new SettingOutcome(journal.Operation, "Applied", "Selections saved. No containers changed.", History:journal.History);
                    SaveSettings(SettingsFile(org), new SettingStore(change.Catalog, outcome, Promote(store, change.Release)));
                    ArchiveOutcome(org, outcome);
                    return Results.Ok(outcome);
                }
                SaveSettings(JournalFile(org), journal);
            }
            changingSettings = true;
            _ = Task.Run(() => RunSettingsAsync(org, journal, change, actor, permits, recovery?.Review));
            return Results.Accepted(value:new SettingOutcome(journal.Operation, "Applying", "Checking the affected services."));
        }
        finally { gate.Release(); }
    }

    private async Task RunSettingsAsync(Guid org, SettingJournal journal, SettingChange? change,
        RolloutApproval actor, RolloutPermissions permits, RecoveryReview? recovery)
    {
        void Record(string service, string action)
        {
            journal = journal with { History = [..journal.History ?? [], new(DateTime.UtcNow, actor.Membership, service, action)] };
            SaveSettings(JournalFile(org), journal);
        }

        async Task AuthorizeAsync(bool committed, CancellationToken token)
        {
            CheckDeployments(org, journal, committed);
            if ((await LocalMonitoring.TargetAsync(org, token)).Id != actor.Destination.Engine ||
                !await permits.AllowedAsync(org, journal.Operation, actor, token))
            {
                Record("", "Approval or target could no longer be verified");
                throw new RolloutPaused();
            }
        }

        try
        {
            if (change is not null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                var completed = 0;
                var serviceName = "";
                try
                {
                    foreach (var step in journal.Steps)
                    {
                        serviceName = Service(step);
                        var app = Receipt(ReceiptFile(org, step.Application)).Application;
                        var member = app.Members.Single(m => m.Launch.Id == step.Previous.Launch.Id);
                        var current = Store(org);
                        if (current.Catalog.Revision != change.Previous || !AllowsGrants(org, app, Grants(org)) ||
                            change.Connection?.Server is { } server &&
                            await VerifiedConnectionAsync(org, ReadSettings(org, current), server, timeout.Token) is null)
                            throw new InvalidOperationException();
                        var values = ProtectedValues(org, current, app, member.Service, change.Release)
                            ?? throw new InvalidOperationException();
                        if (change.Release is null)
                            foreach (var update in change.Updates.Where(u => u.Launch == member.Launch.Id))
                                values.Add(update.Slot.Variable, update.After);
                        await ReplaceSettingsAsync(org, Get(org, Guid.Empty, member.Service), member, step.Previous, step.Candidate,
                            values, timeout.Token, reviewedRevision:change.Previous,
                            replaceStopped:Invalidated(current, step.PreviousLinks, member.Service), authorize:async () =>
                            {
                                await AuthorizeAsync(false, timeout.Token);
                                Record(member.Service, "Replacing on the same image");
                            });
                        completed++;
                        Record(member.Service, "Replacement ready");
                    }
                    using var commit = await DeliveryAsync(org, timeout.Token);
                    var latest = Store(org);
                    if (latest.Catalog.Revision != change.Previous || change.Connection?.Server is { } finalServer &&
                        await VerifiedConnectionAsync(org, ReadSettings(org, latest), finalServer, timeout.Token) is null)
                        throw new InvalidOperationException();
                    foreach (var step in journal.Steps)
                    {
                        var app = Receipt(ReceiptFile(org, step.Application)).Application;
                        var member = app.Members.Single(m => m.Service == Service(step));
                        if (!AllowsGrants(org, app, Grants(org)) ||
                            await InspectAsync(Get(org, Guid.Empty, member.Service), step.Candidate, timeout.Token)
                                is not { Status:"Running" } run ||
                            await ObserveHttpAsync(member, run.HostPort, timeout.Token) != "Passed") throw new InvalidOperationException();
                    }
                    await AuthorizeAsync(false, timeout.Token);
                    SaveSettings(SettingsFile(org), new SettingStore(change.Catalog,
                        new(journal.Operation, "Applied", "Updated the affected services and checked readiness.", History:journal.History), Promote(latest, change.Release)));
                    Record("", "Revision committed");
                }
                catch (RolloutPaused) { return; }
                catch (Exception ex)
                {
                    Record(serviceName, "Could not verify the replacement");
                    if (completed > 0 || lifetime.ApplicationStopping.IsCancellationRequested) return;
                    logger.LogWarning("Setting change {Operation} failed ({Error}). Checking recovery options.", journal.Operation, ex.GetType().Name);
                }
            }
            using var timeoutCleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct = timeoutCleanup.Token;
            var store = Store(org);
            var committed = store.Last is { Status:"Applied" } && store.Last.Operation == journal.Operation;
            var forwardOnly = false;
            foreach (var step in journal.Steps)
            {
                var keep = committed ? step.Candidate : step.Previous;
                var discard = committed ? step.Previous : step.Candidate;
                var app = Receipt(ReceiptFile(org, step.Application)).Application;
                var service = keep.Launch.Source!.Container!.ServiceName!;
                var member = app.Members.Single(m => m.Service == service);
                if (member.Launch != keep.Launch && member.Launch != discard.Launch) throw new InvalidOperationException();
                var berth = Get(org, Guid.Empty, service);
                var nextLinks = CandidateLinks(step, app, store, journal.Release);
                var keptLinks = committed ? nextLinks : step.PreviousLinks ?? app.SecretLinks;
                BerthRun retained;
                bool invalid;
                using (await DeliveryAsync(org, ct))
                {
                    var state = Store(org);
                    if (recovery is not null && state.Catalog.Revision != recovery.Revision ||
                        !AllowsGrants(org, app, Grants(org)) || journal.Server is { } server &&
                        await VerifiedConnectionAsync(org, ReadSettings(org, state), server, ct) is null)
                        throw new InvalidOperationException();
                    invalid = Invalidated(state, keptLinks, service);
                    forwardOnly |= invalid;
                    retained = await InspectAsync(berth, keep, ct) ?? throw new InvalidOperationException();
                    var other = await InspectAsync(berth, discard, ct);
                    if (recovery is not null)
                    {
                        var expected = recovery.Services.Single(s => s.Service == service);
                        var (prior, next) = committed ? (other, retained) : (retained, other);
                        if (prior?.ContainerId != expected.PreviousId || next?.ContainerId != expected.CandidateId ||
                            (prior?.Status ?? "Absent") != expected.Previous || (next?.Status ?? "Absent") != expected.Candidate)
                            throw new InvalidOperationException();
                    }
                    if (!invalid && retained.Status != "Running" &&
                        ProtectedValues(org, state, app with { SecretLinks = keptLinks }, service, null) is null)
                        throw new InvalidOperationException();
                    await AuthorizeAsync(committed, ct);
                    if (other is { ContainerId: { } unused })
                        await DockerCli.RequireAsync(["container", "rm", "--force", "--volumes", unused], "Could not retire a container.", ct);
                    if (!invalid && retained.Status != "Running")
                        await DockerCli.RequireAsync(["container", "start", retained.ContainerId!], "Could not restart a service.", ct);
                }
                for (var attempt = 0; !invalid; attempt++)
                {
                    retained = await InspectAsync(berth, retained, ct) ?? throw new InvalidOperationException();
                    if (retained.Status == "Running" && await ObserveHttpAsync(member, retained.HostPort, ct) == "Passed") break;
                    if (attempt >= 29) throw new InvalidOperationException();
                    await Task.Delay(500, ct);
                }
                await berth.Gate.WaitAsync(ct);
                try
                {
                    if (committed) berth.Archive(step.Previous with { Status = "Removed", ContainerId = null, HostPort = null });
                    berth.Save(retained);
                }
                finally { berth.Gate.Release(); }
                if (committed && member.Launch != keep.Launch)
                {
                    var links = app.SecretLinks?.Select(l => l.Service != service ? l :
                        nextLinks!.Single(n => n.Service == service && n.Variable == l.Variable)).ToArray();
                    var updated = app with { Revision = journal.Operation, SecretLinks = links, Members = app.Members.Select(m =>
                        m.Service == service ? m with { Launch = keep.Launch } : m).ToArray() };
                    if (!updated.IsOrdered()) throw new InvalidOperationException();
                    SaveGroup(org, updated, "Active");
                }
                Record(service, invalid ? "Credential blocked" : committed ? "Replacement verified" : "Previous version verified");
            }
            var gate = admissions[org];
            await gate.WaitAsync(ct);
            try
            {
                var latest = Store(org);
                await AuthorizeAsync(committed, ct);
                SettingOutcome outcome = forwardOnly
                    ? new(journal.Operation, "Replacement required", "No revoked credential was restarted. Review a valid replacement in Shared secrets.", true)
                    : committed ? latest.Last! : new(journal.Operation, "Restored", "Previous containers and settings were restored.");
                outcome = outcome with { History = journal.History };
                ArchiveOutcome(org, outcome);
                SaveSettings(SettingsFile(org), latest with { Last = outcome });
                File.Delete(JournalFile(org));
                // Whoever sees the outcome can start the next change at once.
                changingSettings = false;
            }
            finally { gate.Release(); }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Setting change {Operation} requires recovery ({Error}).", journal.Operation, ex.GetType().Name);
            changingSettings = false;
        }
    }
}
