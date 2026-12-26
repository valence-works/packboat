namespace Packboat.Client;

/// <summary>Turns NuGet packages into an image.</summary>
/// <param name="Name">The short name, such as webshop-api. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Image">The newest published image, with its digest. Empty when nothing was published yet.</param>
/// <param name="PublishedAt">When that was.</param>
public sealed record Project(string Name, string Title, string? Image, DateTimeOffset? PublishedAt);
