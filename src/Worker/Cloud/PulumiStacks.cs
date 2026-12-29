using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Grpc.Core;
using Nuplane.Portal.Persistence;
using Pulumi.Automation;
using Pulumi.Automation.Commands.Exceptions;
using Pulumi.Automation.Events;

namespace Nuplane.Portal.Worker;

/// <summary>One Pulumi stack for one approved resource. The project and stack names locate saved state, so they must never change.</summary>
internal sealed record PulumiStack(string Project, string Name, string Subject, PulumiFn Program, Dictionary<string, string?> ProviderEnvironment)
{
    /// <summary>What each logical resource is in the cloud. Resources that are not listed stay in the preview's totals only.</summary>
    public IReadOnlyDictionary<string, PulumiResource>? Resources { get; init; }
}

/// <param name="Id">The provider's ID. It is known in advance, so an interrupted run can find what it already created. A name in braces
/// stands for that setting of the resource.</param>
internal sealed record PulumiResource(string Kind, string Name, string Id);

/// <summary>Previews a stack, then applies exactly the plan that was previewed.</summary>
internal sealed class PulumiStacks(IConfiguration configuration)
{
    public async Task<(string Plan, CloudPreview Summary)> PreviewAsync(PulumiStack definition, CancellationToken ct)
    {
        var directory = Directory.CreateTempSubdirectory("nuplane-infra-");
        try
        {
            using var stack = await StackAsync(definition, directory.FullName, ct);
            // Pulumi can refresh within a preview, but then the plan contains values that only the cloud filled in.
            await RefreshAsync(definition, stack, ct);
            var planPath = Path.Combine(directory.FullName, "preview.json");
            var resources = new List<CloudPreviewResource>();
            var preview = await RunAsync(definition, report =>
            {
                resources.Clear();
                return stack.PreviewAsync(new PreviewOptions
                {
                    Plan = planPath,
                    OnEvent = change =>
                    {
                        report(change);
                        if (change.ResourcePreEvent?.Metadata is { Op: OperationType.Create } step && Resource(definition, step.Urn) is { } resource)
                            resources.Add(new(resource.Kind, resource.Name));
                    }
                }, ct);
            }, changesCloud: false);
            if (preview.ChangeSummary.Keys.Any(change => change is not (OperationType.Create or OperationType.Same or OperationType.Read)))
                throw new CloudOperationException($"The preview would change existing infrastructure. Review the {definition.Subject} stack with your administrator.");
            var settings = await stack.Workspace.GetStackSettingsAsync(stack.Name, ct);
            var approval = new PulumiApproval(await File.ReadAllTextAsync(planPath, ct), settings);
            return (PortalJson.Encode(approval), new(preview.ChangeSummary.ToDictionary(change => change.Key.ToString(), change => change.Value),
                definition.Resources is null ? null : resources));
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
                // The preview compared the plan with what really exists, so compare the same way here.
                await RefreshAsync(definition, stack, ct);
                outputs = (await RunAsync(definition, report => stack.UpAsync(new UpOptions
                {
                    Plan = planPath, Message = message, ShowSecrets = false, OnEvent = report
                }, ct))).Outputs;
            }
            return name => outputs.TryGetValue(name, out var output) && output is { IsSecret: false, Value: string value } ? value :
                throw new InvalidDataException($"The Pulumi stack did not produce {name}.");
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>
    /// Updates the saved state to what exists, including what an interrupted run was still creating. Such a resource is first
    /// recorded as if it exists. The refresh reads it from the cloud, and drops it when it isn't there. Pulumi's own option for
    /// this (ImportPendingCreates) forgets the resource in version 3.278.
    /// </summary>
    private static async Task RefreshAsync(PulumiStack definition, WorkspaceStack stack, CancellationToken ct)
    {
        var state = await ExportAsync(stack, ct);
        var pending = Pending(state).Where(item => Resource(definition, (string)item["resource"]!["urn"]!) is not null).ToArray();
        foreach (var operation in pending)
        {
            var resource = operation["resource"]!.DeepClone();
            resource["id"] = Regex.Replace(Resource(definition, (string)resource["urn"]!)!.Id, @"\{(\w+)\}", input => (string)resource["inputs"]![input.Groups[1].Value]!);
            Resources(state).Add(resource);
            state["deployment"]!["pending_operations"]!.AsArray().Remove(operation);
        }
        if (pending.Length > 0) await UnlockedAsync(() => ImportAsync(stack, state, ct));
        var requested = Unread(definition, state).ToDictionary(item => (string)item["urn"]!, item => item["inputs"]);
        try
        {
            await UnlockedAsync(() => RunAsync(definition, report => stack.RefreshAsync(new RefreshOptions { ShowSecrets = false, OnEvent = report }, ct)));
        }
        // Pulumi saves what it could read, so that part needs the repair too. After a cancellation the stack may belong to another worker.
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await RepairAsync();
            throw;
        }
        await RepairAsync();

        // A refresh takes a changed version stamp for something the program asked for. Without earlier outputs to compare with, it
        // does that with every default that the cloud filled in. The next plan would want to remove those values, so put back
        // what the program did ask for. A shutdown doesn't stop this, because after a crash right here only an administrator can
        // repair the defaults.
        async Task RepairAsync()
        {
            var refreshed = await ExportAsync(stack, CancellationToken.None);
            var repaired = false;
            foreach (var resource in Resources(refreshed).OfType<JsonNode>())
            {
                if (requested.TryGetValue((string)resource["urn"]!, out var inputs))
                {
                    resource["inputs"] = inputs?.DeepClone();
                    repaired = true;
                }
                repaired |= RemoveStamps(resource["inputs"]);
            }
            if (repaired) await ImportAsync(stack, refreshed, CancellationToken.None);
        }

        async Task UnlockedAsync(Func<Task> run)
        {
            try { await run(); }
            catch (ConcurrentUpdateException)
            {
                // The database lets one worker at a time work on a stack, so this lock belongs to a run that was interrupted.
                await stack.CancelAsync(ct);
                await run();
            }
        }
    }

    /// <summary>Azure gives each part of a resource an etag that changes with every update. No program sets one.</summary>
    private static bool RemoveStamps(JsonNode? inputs) => inputs switch
    {
        JsonObject values => values.Remove("etag") | values.Aggregate(false, (found, value) => RemoveStamps(value.Value) | found),
        JsonArray items => items.Aggregate(false, (found, item) => RemoveStamps(item) | found),
        _ => false
    };

    private static Task ImportAsync(WorkspaceStack stack, JsonNode state, CancellationToken ct) =>
        stack.ImportStackAsync(StackDeployment.FromJsonString(state.ToJsonString()), ct);

    /// <summary>Resources that were recorded after an interruption but never read from the cloud, also when that refresh failed.</summary>
    private static JsonNode[] Unread(PulumiStack definition, JsonNode state) => Resources(state).OfType<JsonNode>()
        .Where(item => item["outputs"] is null && Resource(definition, (string)item["urn"]!) is not null).ToArray();

    private static JsonArray Resources(JsonNode state) => state["deployment"]?["resources"] as JsonArray ?? [];

    private static async Task<JsonNode> ExportAsync(WorkspaceStack stack, CancellationToken ct) =>
        JsonNode.Parse((await stack.ExportStackAsync(ct)).Json.GetRawText())!;

    private static JsonNode[] Pending(JsonNode state) => state["deployment"]?["pending_operations"] is not JsonArray pending ? [] :
        pending.OfType<JsonNode>().Where(item => (string?)item["type"] == "creating").ToArray();

    private static PulumiResource? Resource(PulumiStack definition, string urn) =>
        definition.Resources?.GetValueOrDefault(urn[(urn.LastIndexOf("::", StringComparison.Ordinal) + 2)..]);

    /// <summary>
    /// The connections that Pulumi keeps to the engine and its monitor, by port. A test fails when a newer Pulumi has them somewhere else.
    /// </summary>
    internal static readonly IDictionary[] Connections = [.. new[] { ("Pulumi.GrpcEngine", "_engineChannels"), ("Pulumi.GrpcMonitor", "_monitorChannels") }
        .Select(field => typeof(Pulumi.Deployment).Assembly.GetType(field.Item1)?.GetField(field.Item2, BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null))
        .OfType<IDictionary>()];

    /// <summary>
    /// Runs a Pulumi command and turns the first error about a resource into a reason that an owner can act on.
    /// Every command starts an engine on random local ports, and Pulumi keeps its connection to each port it ever used. When the port of
    /// a stopped engine comes back, that connection still counts as broken, so forget them all first. A command that runs at the same time
    /// keeps the ones it has. When a connection breaks anyway, try once more. A command that changes the cloud is only tried again when
    /// it didn't get to any resource.
    /// </summary>
    private static async Task<T> RunAsync<T>(PulumiStack definition, Func<Action<EngineEvent>, Task<T>> run, bool changesCloud = true)
    {
        for (var retry = true; ; retry = false)
        {
            var errors = new ConcurrentQueue<DiagnosticEvent>();
            var reached = false;
            foreach (var known in Connections) known.Clear();
            try
            {
                return await run(change =>
                {
                    reached |= change.ResourcePreEvent is { } step && !IsStack(step.Metadata.Urn);
                    if (change.DiagnosticEvent is not { Severity: "error" } error) return;
                    errors.Enqueue(error);
                    reached |= error.Urn is { Length: > 0 } urn && !IsStack(urn);
                });
            }
            catch (Exception error) when (retry && !(changesCloud && reached) && IsBrokenConnection(error))
            {
                // The loop runs the command once more.
            }
            catch (Exception error) when (error is not (OperationCanceledException or ConcurrentUpdateException))
            {
                var messages = errors.Where(item => item.Urn is { Length: > 0 } urn && !IsStack(urn))
                    .Select(item => (item.Urn, Text: Regex.Replace(item.Message, @"<\{%.*?%\}>|\s+", match => match.Value[0] == '<' ? "" : " ").Trim())).ToArray();
                if (messages.Any(item => item.Text.Contains("not allowed by the plan", StringComparison.Ordinal)))
                    throw new CloudOperationException($"The infrastructure of this {definition.Subject} changed after the plan was made. Request a new plan.");
                // The engine also complains about everything that depended on the failed resource.
                if (messages.FirstOrDefault(item => !item.Text.StartsWith("expected resource operations", StringComparison.Ordinal)) is not { Urn: { } failed } first) throw;
                throw new CloudOperationException($"{Resource(definition, failed)?.Kind ?? "A resource"}: {first.Text}");
            }
        }
    }

    private static bool IsStack(string urn) => urn.Contains("::pulumi:pulumi:Stack::", StringComparison.Ordinal);

    /// <summary>An engine that stops because of a failed resource answers "unavailable" too. Only the client adds the cause.</summary>
    private static bool IsBrokenConnection(Exception? error) =>
        error is RpcException { StatusCode: StatusCode.Unavailable, Status.DebugException: not null } ||
        (error is AggregateException all ? all.InnerExceptions.Any(IsBrokenConnection) : error is not null && IsBrokenConnection(error.InnerException));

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
