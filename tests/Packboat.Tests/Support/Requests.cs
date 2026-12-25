using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Support;

/// <summary>Work that the portal hands to the worker and the runner.</summary>
internal static class Requests
{
    internal static OperationInput Plan(RunnerFeedAccess? feed = null) => Operation(OperationKind.Plan) with
        { DependencyFeedId = Guid.NewGuid(), FeedAccess = feed };

    internal static OperationInput Publish(bool managed) => Operation(OperationKind.Publish) with
        { ParentId = Guid.NewGuid(), Destination = new(Guid.NewGuid(), "shopimages.azurecr.io", "team/shop", managed) };

    internal static OperationInput Build() => Operation(OperationKind.Build) with { ParentId = Guid.NewGuid() };

    private static OperationInput Operation(OperationKind kind) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), kind,
        null, "shop", "1.0.0", Convert.ToBase64String(new byte[64]), Seed.BaseImage, "{}", "linux/amd64");
}
