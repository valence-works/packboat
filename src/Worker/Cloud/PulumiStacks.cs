using System.Collections.Immutable;
using Nuplane.Portal.Persistence;
using Pulumi.Automation;

namespace Nuplane.Portal.Worker;

/// <summary>One Pulumi stack for one approved resource. The project and stack names locate saved state, so they must never change.</summary>
internal sealed record PulumiStack(string Project, string Name, string Subject, PulumiFn Program, Dictionary<string, string?> ProviderEnvironment)
{
    /// <summary>Turns a logical resource name into what a reviewer reads. Resources without a description stay in the totals only.</summary>
    public Func<string, (string Kind, string Name)?>? Describe { get; init; }
}

/// <summary>Previews a stack, then applies exactly the plan that was previewed.</summary>
internal sealed class PulumiStacks(IConfiguration configuration)
{
    public async Task<(string Plan, CloudPreview Summary)> PreviewAsync(PulumiStack definition, CancellationToken ct)
    {
        var directory = Directory.CreateTempSubdirectory("nuplane-infra-");
        try
        {
            using var stack = await StackAsync(definition, directory.FullName, ct);
            var planPath = Path.Combine(directory.FullName, "preview.json");
            var resources = new List<CloudPreviewResource>();
            var preview = await stack.PreviewAsync(new PreviewOptions
            {
                Plan = planPath, Refresh = true,
                OnEvent = change =>
                {
                    if (change.ResourcePreEvent?.Metadata is { Op: OperationType.Create } step && definition.Describe?.Invoke(step.Urn[(step.Urn.LastIndexOf("::", StringComparison.Ordinal) + 2)..]) is { } resource)
                        resources.Add(new(resource.Kind, resource.Name));
                }
            }, ct);
            if (preview.ChangeSummary.Keys.Any(change => change is not (OperationType.Create or OperationType.Same or OperationType.Read)))
                throw new CloudOperationException($"The preview would change existing infrastructure. Review the {definition.Subject} stack with your administrator.");
            var settings = await stack.Workspace.GetStackSettingsAsync(stack.Name, ct);
            var approval = new PulumiApproval(await File.ReadAllTextAsync(planPath, ct), settings);
            return (PortalJson.Encode(approval), new(preview.ChangeSummary.ToDictionary(change => change.Key.ToString(), change => change.Value),
                definition.Describe is null ? null : resources));
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>Returns the stack's outputs. Outputs are identifiers, so a secret output is an error.</summary>
    public async Task<Func<string, string>> ApplyAsync(PulumiStack definition, Guid operation, string plan, CancellationToken ct)
    {
        var directory = Directory.CreateTempSubdirectory("nuplane-infra-");
        try
        {
            using var stack = await StackAsync(definition, directory.FullName, ct);
            var message = $"Nuplane {definition.Subject} request {operation:N}";
            var last = (await stack.GetHistoryAsync(new HistoryOptions { PageSize = 1, ShowSecrets = false }, ct)).FirstOrDefault();
            // Reconcile a worker restart after Pulumi committed the same operation.
            IImmutableDictionary<string, OutputValue> outputs;
            if (last is { Result: UpdateState.Succeeded } && last.Message == message)
                outputs = await stack.GetOutputsAsync(ct);
            else
            {
                var approval = PortalJson.Decode<PulumiApproval>(plan);
                if (approval.Settings is not null) await stack.Workspace.SaveStackSettingsAsync(stack.Name, approval.Settings, ct);
                var planPath = Path.Combine(directory.FullName, "approved.json");
                await File.WriteAllTextAsync(planPath, approval.Plan, ct);
                outputs = (await stack.UpAsync(new UpOptions { Plan = planPath, Message = message, ShowSecrets = false }, ct)).Outputs;
            }
            return name => outputs.TryGetValue(name, out var output) && output is { IsSecret: false, Value: string value } ? value :
                throw new InvalidDataException($"The Pulumi stack did not produce {name}.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed record PulumiApproval(string Plan, StackSettings? Settings);

    private async Task<WorkspaceStack> StackAsync(PulumiStack definition, string workDir, CancellationToken ct)
    {
        var backend = configuration["Cloud:PulumiBackend"] ?? throw new InvalidOperationException("Configure a Pulumi state backend.");
        var name = configuration["Cloud:PulumiOrganization"] is { Length: > 0 } organization
            ? $"{organization}/{definition.Project}/{definition.Name}" : definition.Name;
        var options = new InlineProgramArgs(definition.Project, name, definition.Program)
        {
            WorkDir = workDir,
            ProjectSettings = new ProjectSettings(definition.Project, ProjectRuntimeName.Dotnet) { Backend = new ProjectBackend { Url = backend } },
            EnvironmentVariables = definition.ProviderEnvironment,
            SecretsProvider = configuration["Cloud:PulumiSecretsProvider"],
            PulumiHome = configuration["Cloud:PulumiHome"]
        };
        if (configuration["Cloud:PulumiPassphrase"] is { Length: > 0 } passphrase)
            options.EnvironmentVariables["PULUMI_CONFIG_PASSPHRASE"] = passphrase;
        if (configuration["Cloud:PulumiAccessToken"] is { Length: > 0 } token)
            options.EnvironmentVariables["PULUMI_ACCESS_TOKEN"] = token;
        return await LocalWorkspace.CreateOrSelectStackAsync(options, ct);
    }
}
