using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class RunnerRequest
{
    public static bool IsValid(OperationInput input) =>
        input.OrganizationId != Guid.Empty && input.ProjectId != Guid.Empty && input.OperationId != Guid.Empty &&
        input.PackageId != Guid.Empty && Enum.IsDefined(input.Kind) && input.ParentId != Guid.Empty &&
        (input.Kind == OperationKind.Plan) == (input.ParentId is null) &&
        input.Platform is "linux/amd64" or "linux/arm64" &&
        input.NuGetId is { } packageId && PackageIdentity.IsId(packageId) &&
        input.Version is { } version && PackageIdentity.IsVersion(version) &&
        (input.Automatic is null || (input.DependencyFeedId.HasValue && input.Automatic.BaselinePlanId != Guid.Empty &&
            input.Automatic.BaselineBuildId != Guid.Empty && input.Automatic.WatchRevision > 0)) &&
        (input.AdditionalPackages?.Length ?? 0) < 32 &&
        input.DirectPackages().All(p => p.PackageId != Guid.Empty && p.NuGetId is not null && PackageIdentity.IsId(p.NuGetId) &&
            p.Version is not null && PackageIdentity.IsVersion(p.Version)) &&
        input.DirectPackages().DistinctBy(p => p.NuGetId).Count() == input.DirectPackages().Length &&
        ValidFeedAccess(input);

    private static bool ValidFeedAccess(OperationInput input)
    {
        if (input.Kind != OperationKind.Plan || input.DependencyFeedId is null) return input.FeedAccess is null;
        return input.FeedAccess is { Grant.Length: >= 66 and <= 80 } access && InternalAddress.Accepts(access.Endpoint);
    }
}
