using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Keeps templates and makes applications from them.</summary>
internal static class Templates
{
    private const int Attempts = 10;

    public static void MapTemplates(this IEndpointRouteBuilder api)
    {
        var templates = api.MapGroup("/templates").WithTags("Templates");
        templates.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) =>
                Results.Ok((await ApplicationTemplates.ReadAsync(db, http.Caller().OrganizationId, ct)).Select(row =>
                    new Template(row.Name, row.Title, row.Details.Summary, row.Details.Category, row.Details.Website, row.Source, row.SavedUtc is { } saved ? Reading.Utc(saved) : null,
                        // What exactly is wrong quotes the file, so only the template itself says that.
                        row.Problem is null ? null : "This Packboat can’t read the file."))))
            .RequirePermission(Permission.ApplicationsRead).WithSummary("Lists the templates of the organization and those of Packboat").Produces<Template[]>();

        // The file has settings of an application, and only people who may change those see them anywhere else.
        var editing = templates.MapGroup("").RequirePermission(Permission.ApplicationsEdit);
        editing.MapGet("/{template}", ReadAsync).WithSummary("Shows a template and what it needs from you").Produces<TemplateContent>().Refuses(StatusCodes.Status404NotFound);
        editing.MapGet("/{template}/images", ImagesAsync).WithSummary("Checks which images of a template the organization can use").Produces<TemplateImage[]>()
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict).ExplainsTrouble();
        editing.MapPost("", SaveAsync).WithSummary("Saves a template for the organization, or replaces it").Produces<SavedTemplate>().Produces<SavedTemplate>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        editing.MapDelete("/{template}", RemoveAsync).WithSummary("Removes a template of the organization").Produces(StatusCodes.Status204NoContent)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        editing.MapPost("/{template}/applications", UseAsync).WithSummary("Makes a new application from a template").Produces<SavedApplication>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict).ExplainsTrouble();
    }

    private static async Task<IResult> ReadAsync(string template, HttpContext http, PortalDb db, CancellationToken ct)
    {
        if (await ApplicationTemplates.FindAsync(db, http.Caller().OrganizationId, template, ct) is not { } found) return Unknown(template);
        TemplateQuestion[] Needed(bool secret) => [.. (found.Content?.Definition.Services ?? []).SelectMany(service => service.Settings.Where(setting => (secret ? setting.Asked : !setting.Secret && setting.Value is null))
            .Select(setting => new TemplateQuestion(service.Name, setting.Name, found.Details.Ask.About(service.Name, setting.Name))))];
        return Results.Ok(new TemplateContent(found.Name, found.Title, found.Source, found.Version, found.File, Needed(secret: false), Needed(secret: true),
            [.. (found.Content?.Definition.Resources ?? []).Select(resource => new TemplateDatabase(resource.Name, resource.Kind))], found.Problem));
    }

    private static async Task<IResult> ImagesAsync(string template, HttpContext http, PortalDb db, LocalBerthClient runner, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        if (await ApplicationTemplates.FindAsync(db, organization, template, ct) is not { } found) return Unknown(template);
        if (found.Content is null) return Unreadable(found);
        return Results.Ok((await OciRuntimeEndpoints.CheckImagesAsync(organization, found.Content.Definition, runner, db, config, registries, ct))
            .Select(row => new TemplateImage(row.Service.Name, ApplicationFile.Image(row.Service), row.Problem)));
    }

    private static async Task<IResult> SaveAsync(SaveTemplate input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        if (input.Name is not null && !ShortName.IsValid(input.Name)) return PublicApi.InvalidName.AsResult();
        if (input.BasedOn < 0) return Refusal.Invalid("invalid-version", "Send the number of a version in basedOn, or 0 when there is none yet.").AsResult();
        // What Packboat checks is exactly what it saves.
        var file = input.File?.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        ReadApplication content;
        try { content = ApplicationFile.Read(file); }
        catch (ApplicationFileException problem) { return problem.Refusal.AsResult(); }
        // An image that can't be reached is no reason to refuse. Another Packboat, or this one later, may reach it.
        if ((content.Problem() ?? content.UnusableDatabase()) is { } wrong) return wrong.Refusal.AsResult();

        var (organization, title) = (http.Caller().OrganizationId, content.Definition.Name);
        for (var attempt = 1; ; attempt++)
        {
            // The name is chosen from the same rows that are saved. When somebody else changes one of them in between, saving fails and this looks again.
            var rows = await db.ApplicationTemplates.Where(row => row.OrganizationId == organization && (input.Name == null || row.Name == input.Name)).ToListAsync(ct);
            var (name, unclear) = input.Name is not null ? (input.Name, null)
                : Names.ByTitle(title, "template", rows.Where(row => row.File is not null).Select(ApplicationTemplates.Offer).Select(row => (row.Name, row.Title)));
            if (name is null) return unclear!.AsResult();
            var row = rows.Find(row => row.Name == name);
            var added = row?.File is null;
            if (row?.File == file) return Results.Ok(new SavedTemplate(name, title, row!.Version, Changed: false));
            if (input.BasedOn is { } edited && edited != (added ? 0 : row!.Version))
                return Refusal.Conflict(OciRuntimeEndpoints.NewerVersion, added ? $"There is no template {name} any more." : $"The newest version of {name} is {row!.Version}. Read it, and make your change again.").AsResult();
            if (row is null) db.ApplicationTemplates.Add(row = new() { OrganizationId = organization, Name = name });
            (row.File, row.Version, row.SavedUtc) = (file, row.Version + 1, clock.GetUtcNow().UtcDateTime);
            try
            {
                await db.SaveChangesAsync(ct);
                return Results.Json(new SavedTemplate(name, title, row.Version, Changed: true), statusCode: added ? StatusCodes.Status201Created : StatusCodes.Status200OK);
            }
            // Somebody else saved it at the same moment, so look again.
            catch (DbUpdateException) when (attempt < Attempts) { db.ChangeTracker.Clear(); }
        }
    }

    private static async Task<IResult> RemoveAsync(string template, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        // The row stays without its file. A new template with this name then goes on counting, and never looks like the one that somebody saw before.
        if (await db.ApplicationTemplates.Where(row => row.OrganizationId == organization && row.Name == template && row.File != null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.File, (string?)null).SetProperty(row => row.Version, row => row.Version + 1), ct) > 0) return Results.NoContent();
        return ApplicationTemplates.BuiltIn.Any(row => row.Name == template)
            ? Refusal.Conflict("built-in", $"{template} comes with Packboat, so you can’t remove it. A template of your own with the same name replaces it.").AsResult() : Unknown(template);
    }

    private static async Task<IResult> UseAsync(string template, UseTemplate? input, HttpContext http, PortalDb db, LocalBerthClient runner, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        if (input?.Name is { } chosen && !ShortName.IsValid(chosen)) return PublicApi.InvalidName.AsResult();
        if (await ApplicationTemplates.FindAsync(db, organization, template, ct) is not { } found) return Unknown(template);
        if (found.Content is null) return Unreadable(found);
        var (application, wrong) = ApplicationTemplates.Fill(found.Content, input ?? new());
        if (application is null) return wrong!.AsResult();
        // There is no file here, so a mistake is in the title or in an answer.
        if (application.Problem() is { } problem) return Refusal.Invalid("invalid-application", problem.Message).AsResult();
        var title = application.Definition.Name;
        var name = input?.Name ?? ShortName.From(title, "application");
        if (await TakenAsync() is { } taken) return taken;
        var (definition, unknown) = await OciRuntimeEndpoints.LookUpAsync(organization, application, null, runner, db, config, registries, ct, template: true);
        if (definition is null) return unknown!.AsResult();
        var (saved, refusal) = await OciRuntimeEndpoints.StoreVersionAsync(organization, definition, null, null, name, runner, db, config, ct, found.Origin);
        if (saved is not null) return Results.Json(new SavedApplication(name, title, saved.Reference.Version, Changed: true), statusCode: StatusCodes.Status201Created);
        // Somebody else took the name at the same moment.
        return refusal!.Code == OciRuntimeEndpoints.NewerVersion && await TakenAsync() is { } late ? late : refusal.AsResult();

        // A template always makes something new. Running this twice must not change the application of the first time.
        async Task<IResult?> TakenAsync() => (await Names.ReadAsync(db, organization, NamedKind.Application, ct)).Find(row => row.Name == name) is { } other
            ? Refusal.Conflict("name-taken", $"There already is an application {other.Title}. Choose another name.").AsResult() : null;
    }

    private static IResult Unreadable(OfferedTemplate template) =>
        Refusal.Conflict("unreadable-template", $"This Packboat can’t read the template {template.Name}. {template.Problem} Save the corrected file, or update Packboat if a newer one saved it.").AsResult();

    private static IResult Unknown(string template) => new Refusal(StatusCodes.Status404NotFound, "unknown-template", $"There is no template {template}.").AsResult();
}
