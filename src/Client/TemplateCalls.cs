namespace Packboat.Client;

/// <summary>Keeps templates, and starts applications with them. A template is named by its short name, such as orchard-core.</summary>
public sealed class TemplateCalls
{
    private readonly Connection connection;
    internal TemplateCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the templates of your organization and those that come with Packboat.</summary>
    public Task<Result<Template[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Template[]>("templates", ct);

    /// <summary>Shows a template: its file, and what it needs from you.</summary>
    public Task<Result<TemplateContent>> GetAsync(string template, CancellationToken ct = default) => connection.GetAsync<TemplateContent>(Address(template), ct);

    /// <summary>Checks which images of a template you can use. This asks their registries, so it can take a while.</summary>
    public Task<Result<TemplateImage[]>> CheckImagesAsync(string template, CancellationToken ct = default) => connection.GetAsync<TemplateImage[]>(Address(template) + "/images", ct);

    /// <summary>Saves a template for your organization, or replaces it. You can run this again and again.</summary>
    /// <param name="file">The content of the file, in YAML or in JSON.</param>
    /// <param name="name">The short name. Without one, Packboat looks for the template with the name in the file, and otherwise makes a short name from it.</param>
    /// <param name="basedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that your organization must not have it yet.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<SavedTemplate>> SaveAsync(string file, string? name = null, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<SavedTemplate>(HttpMethod.Post, "templates", new SaveTemplate(file, name, basedOn), ct);

    /// <summary>Removes a template of your organization. Applications that were made from it stay as they are.</summary>
    public Task<Result<Nothing>> RemoveAsync(string template, CancellationToken ct = default) => connection.SendAsync<Nothing>(HttpMethod.Delete, Address(template), null, ct);

    /// <summary>Makes a new application from a template. Deploy it like any other.</summary>
    public Task<Result<SavedApplication>> UseAsync(string template, UseTemplate? choices = null, CancellationToken ct = default) =>
        connection.SendAsync<SavedApplication>(HttpMethod.Post, Address(template) + "/applications", choices ?? new(), ct);

    private static string Address(string template) => "templates/" + Connection.Part(template);
}
