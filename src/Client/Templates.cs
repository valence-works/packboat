using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>A template, which is an application file that you can start an application with.</summary>
/// <param name="Name">The short name, such as orchard-core.</param>
/// <param name="Title">The name as people read it, such as Orchard Core.</param>
/// <param name="Summary">What it is, in one sentence.</param>
/// <param name="Category">What kind of thing it is, such as Websites.</param>
/// <param name="Website">Where to read more.</param>
/// <param name="Source">Who offers it. A template of your organization replaces one of Packboat with the same name.</param>
/// <param name="SavedAt">When your organization saved it.</param>
/// <param name="Problem">Set when Packboat can't read the file, for example because a newer Packboat saved it. The template itself says why.</param>
public sealed record Template(string Name, string Title, string? Summary, string? Category, string? Website, TemplateSource Source, DateTimeOffset? SavedAt, string? Problem);

/// <summary>Who offers a template.</summary>
[JsonConverter(typeof(JsonText<TemplateSource>))]
public enum TemplateSource
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>Somebody of your organization saved it.</summary>
    Organization,
    /// <summary>It comes with Packboat.</summary>
    Packboat
}

/// <summary>What a template contains.</summary>
/// <param name="Name">The short name.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Source">Who offers it.</param>
/// <param name="Version">Goes up when somebody saves it. It is 0 for a template of Packboat.</param>
/// <param name="File">The template itself, as somebody sent it. Another Packboat can use the same file.</param>
/// <param name="Questions">The settings without a default. What you don't answer, each environment has to fill in.</param>
/// <param name="Secrets">The secrets, which you send when you deploy.</param>
/// <param name="Databases">The database servers that it needs.</param>
/// <param name="Problem">Why Packboat can't read the file. Empty when all is well.</param>
public sealed record TemplateContent(string Name, string Title, TemplateSource Source, int Version, string File, TemplateQuestion[] Questions, TemplateQuestion[] Secrets, TemplateDatabase[] Databases, string? Problem);

/// <summary>A database server that a template needs.</summary>
/// <param name="Name">The name of the server in the template.</param>
/// <param name="Kind">What it is, such as <c>postgresql</c>.</param>
public sealed record TemplateDatabase(string Name, string Kind);

/// <summary>Something that a template needs from you.</summary>
/// <param name="Service">The service that gets it.</param>
/// <param name="Name">The name of the setting.</param>
/// <param name="About">What to fill in, in words, if the template says so.</param>
public sealed record TemplateQuestion(string Service, string Name, string? About);

/// <summary>An image of a template, and whether your organization can use it.</summary>
/// <param name="Service">The service that runs it.</param>
/// <param name="Image">The image.</param>
/// <param name="Problem">Why you can't use it, such as a registry that Packboat doesn't know. Empty when all is well.</param>
public sealed record TemplateImage(string Service, string Image, string? Problem);

/// <summary>A template to save for your organization.</summary>
/// <param name="File">An application file, in YAML or in JSON. Its part "template" says what it is and what to ask.</param>
/// <param name="Name">The short name. Without one, Packboat looks for the template with the name in the file, and otherwise makes a short name from it.</param>
/// <param name="BasedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that your organization must not have it yet.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveTemplate(string File, string? Name = null, int? BasedOn = null);

/// <summary>What saving a template did.</summary>
/// <param name="Name">The short name.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Version">Its version now.</param>
/// <param name="Changed">False when it already was the same.</param>
public sealed record SavedTemplate(string Name, string Title, int Version, bool Changed);

/// <summary>An application to make from a template.</summary>
/// <param name="Title">What the application is called. Without it, it gets the name in the template.</param>
/// <param name="Name">The short name. Without one, Packboat takes it from the title.</param>
/// <param name="Answers">Values by service and then by name, for the questions of the template.</param>
/// <param name="Images">Other images by service, for those that you can't use.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UseTemplate(string? Title = null, string? Name = null, Dictionary<string, Dictionary<string, string>>? Answers = null, Dictionary<string, string>? Images = null);
