using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>All settings of a project, and the rules for them.</summary>
internal sealed record ProjectInput(string? Name, Guid? BaseImageId, Guid? FeedId, Guid? RegistryId, string? Repository, string? ShellSettings)
{
    /// <summary>Gives a project these settings, without saving it.</summary>
    public async Task<Refusal?> ApplyAsync(ImageProject project, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var name = Name?.Trim();
        var repository = (Repository ?? "").Trim();
        if (name is not { Length: > 0 and <= 120 }) return Wrong("Enter a project name.");
        if (RegistryId.HasValue ? !WorkspaceAddresses.IsRepository(repository) : repository.Length != 0)
            return Wrong("Choose a destination registry and a lowercase OCI repository path, or leave both blank.");
        if (project.BaseImageId.HasValue && !BaseImageId.HasValue)
            return Wrong("Choose a base image.");
        if (project.RegistryId.HasValue && !RegistryId.HasValue)
            return Wrong("Choose a destination registry.");
        if (project.UsesLegacyBaseImage && BaseImageId.HasValue && !RegistryId.HasValue)
            return Wrong("Choose a destination registry when replacing this project's legacy base image.");
        if (ShellSettings is not { Length: > 0 and <= 65536 } settings) return Wrong("Enter CShells settings as a JSON object.");
        try
        {
            using var document = JsonDocument.Parse(settings);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Wrong("Enter CShells settings as a JSON object.");
        }
        catch (JsonException) { return Wrong("Enter CShells settings as a JSON object."); }

        var ids = new[] { BaseImageId, FeedId, RegistryId }.OfType<Guid>().ToArray();
        var resources = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && ids.Contains(row.Id)).ToListAsync(ct);
        var baseImage = resources.Find(row => row.Id == BaseImageId && row.Kind == ResourceKind.BaseImage);
        var registry = resources.Find(row => row.Id == RegistryId && row.Kind == ResourceKind.Registry);
        if ((BaseImageId.HasValue && baseImage is null) || (RegistryId.HasValue && registry is null) || (FeedId is not null &&
                !resources.Exists(row => row.Id == FeedId && row.Kind == ResourceKind.Feed)))
            return Wrong("Choose resources from this organization.");

        if (registry?.CloudConnectionId is not null && !ManagedRegistry.IsRepository(configuration, repository))
            return Wrong($"Choose a repository under {ManagedRegistry.RepositoryPrefix(configuration)} for a provisioned registry.");

        if (OciSources.Local(registry?.Address) && OciSources.BelongsToAnother(project.OrganizationId, repository))
            return Wrong("That repository belongs to another workspace.");

        project.Name = name;
        if (baseImage is not null) project.BaseImage = baseImage.Address;
        project.BaseImageId = baseImage?.Id;
        project.FeedId = FeedId;
        project.RegistryId = registry?.Id;
        project.Repository = registry is null ? null : repository;
        project.ShellSettings = settings;
        return null;
    }

    private static Refusal Wrong(string message) => Refusal.Invalid("invalid-project", message);
}
