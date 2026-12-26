namespace Packboat.Client;

/// <summary>A place where applications run, such as Demo or Production.</summary>
/// <param name="Name">The short name, such as production. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Domain">Public addresses of applications end with this.</param>
/// <param name="Connected">Whether Packboat can change it now. It can't when its connection to Azure was changed or removed.</param>
public sealed record DeploymentEnvironment(string Name, string Title, string? Domain, bool Connected);
