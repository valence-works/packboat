using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    public async Task<IResult> ReviewDefinitionAsync(Guid org, SavedDefinition saved, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        var sources = await SourcesAsync(org, runner, db, config, ct);
        var draft = DefinitionInputs.Bind(saved.Definition, input, sources, out var error);
        return draft is null ? Invalid(error!) : await ReviewCoreAsync(org, draft, http, ct, saved.Reference);
    }
}
