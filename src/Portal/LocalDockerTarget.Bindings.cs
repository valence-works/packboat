using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    private ITimeLimitedDataProtector BindingReviews(Guid org, Guid id, HttpContext http) =>
        Tickets(org, http, protection).CreateProtector($"binding.v1.{Info.Id}.{id:N}").ToTimeLimitedDataProtector();

    public async Task<IResult> ReviewBindingAsync(Guid org, Guid id, ReviewBinding input, HttpContext http, CancellationToken ct)
    {
        if (!ResourceBinding.ValidScope(input.Scope))
            return Invalid("Use up to 24 lowercase letters, digits or underscores, starting with a letter.");
        var observations = await runner.ReadAsync<ApplicationObservation[]>(org, Slot, "applications", ct);
        var current = observations?.SingleOrDefault(o => o.Receipt.Application.Id == id);
        if (current?.Receipt is not { Phase: "Active", Application: var app } || app.Revision != input.Revision) return Changed();
        var edge = app.Connections?.SingleOrDefault(e => e.Consumer == input.Consumer && e.Binding is not null);
        if (edge?.Binding is not { } binding) return Invalid("Select an existing database binding.");
        if (binding.GrantId is not null) return Invalid("Manage read-only access in Databases.");
        var consumer = app.Members.Single(m => m.Service == input.Consumer);
        var resource = app.Members.Single(m => m.Service == edge.Provider);
        var apps = observations!.Select(o => o.Receipt.Application).ToArray();
        if (!consumer.Owned || consumer.ReadinessPath is null || consumer.Launch.Source!.Container!.Volume is not null ||
            apps.Any(a => a.Id != id && a.Members.Any(m => m.Launch.Id == consumer.Launch.Id)) ||
            app.Connections!.Any(e => e.Provider == input.Consumer))
            return Invalid("Automatic changes require an unshared, stateless HTTP consumer with a readiness check and no dependents.");
        if (current.States[Array.IndexOf(app.Members, resource)] != "Running" ||
            current.States[Array.IndexOf(app.Members, consumer)] != "Running") return Changed();
        var change = new BindingChange(id, input.Revision, input.Consumer, input.Scope, Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), BindingChange.Fingerprint(apps, resource.Launch.Id));
        var ticket = BindingReviews(org, id, http).Protect(PortalJson.Encode(change), TimeSpan.FromMinutes(15));
        var unaffected = apps.Where(a => a.Members.Any(m => m.Launch.Id == resource.Launch.Id))
            .SelectMany(a => (a.Connections ?? []).Where(e => e.Binding is not null && e.Provider == edge.Provider &&
                (a.Id != id || e.Consumer != input.Consumer)).Select(e => $"{a.Name} / {e.Consumer}")).ToArray();
        if (binding.Resolve(resource) is not { } currentBinding) return Changed();
        return Results.Ok(new { ticket, before = binding.Database, after = currentBinding.Rebind(input.Scope, change.Credential).Database,
            consumer = input.Consumer, resource = resource.Service, digest = consumer.Launch.Source.Digest, unaffected });
    }

    public async Task<IResult> ApplyBindingAsync(Guid org, Guid id, ApplyApplication input, HttpContext http, CancellationToken ct)
    {
        if (input.Ticket is not { Length: > 0 and <= 512000 }) return Results.BadRequest();
        BindingChange change;
        try { change = PortalJson.Decode<BindingChange>(BindingReviews(org, id, http).Unprotect(input.Ticket)); }
        catch (CryptographicException) { return Changed(); }
        var apps = await runner.ReadAsync<ApplicationObservation[]>(org, Slot, "applications", ct);
        var app = apps?.SingleOrDefault(o => o.Receipt.Application.Id == id)?.Receipt.Application;
        if (app is null || app.Revision != change.Revision || change.AppId != id) return Changed();
        var source = app.Members.Single(m => m.Service == change.Consumer).Launch.Source!;
        if (!(await SourcesAsync(org, runner, db, config, ct)).Any(source.Matches)) return Changed();
        return await runner.ForwardAsync<ApplicationReceipt>(org, Slot, HttpMethod.Post, $"applications/{id:D}/binding", change,
            receipt => Results.Accepted(value: receipt), ct);
    }

    public Task<IResult> RecoverBindingAsync(Guid org, Guid id, CancellationToken ct) =>
        runner.ForwardAsync<ApplicationReceipt>(org, Slot, HttpMethod.Post, $"applications/{id:D}/recover", null,
            receipt => Results.Accepted(value: receipt), ct);
}
