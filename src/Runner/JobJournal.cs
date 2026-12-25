using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

public sealed class JobJournal(ArtifactPaths paths)
{
    private const string Accepted = "accepted.json";
    private const string Result = "result.json";

    internal static string AcceptedFile(string directory) => Path.Combine(directory, Accepted);

    public string DirectoryFor(Guid org, Guid project, Guid op) => paths.Job(org, project, op);

    public async Task<RunnerReply> AcceptAsync(OperationInput input, CancellationToken ct)
    {
        var directory = DirectoryFor(input.OrganizationId, input.ProjectId, input.OperationId);
        Directory.CreateDirectory(directory);
        var accepted = AcceptedFile(directory);
        var serialized = PortalJson.Encode(input);
        await CreateOnceAsync(accepted, serialized, ct);
        var previous = PortalJson.Decode<OperationInput>(await File.ReadAllTextAsync(accepted, ct));
        if (previous with { FeedAccess = null, AdditionalPackages = null, AdditionalFeedIds = null } !=
                input with { FeedAccess = null, AdditionalPackages = null, AdditionalFeedIds = null } ||
            !(previous.AdditionalPackages ?? []).SequenceEqual(input.AdditionalPackages ?? []) ||
            !(previous.AdditionalFeedIds ?? []).SequenceEqual(input.AdditionalFeedIds ?? []))
            throw new InvalidOperationException("The attempt is already assigned to different inputs.");
        return (await ReadAsync(directory, input.OperationId, ct))!;
    }

    public async Task<RunnerReply?> ReadAsync(string directory, Guid operation, CancellationToken ct)
    {
        if (!File.Exists(AcceptedFile(directory))) return null;
        var result = Path.Combine(directory, Result);
        if (File.Exists(result)) return PortalJson.Decode<RunnerReply>(await File.ReadAllTextAsync(result, ct));
        if (!File.Exists(Path.Combine(directory, "started.json"))) return new RunnerReply(operation.ToString("N"), "Accepted");

        var progress = Path.Combine(directory, "stage.json");
        var stage = File.Exists(progress)
            ? PortalJson.Decode<ExecutionStage>(await File.ReadAllTextAsync(progress, ct))
            : (ExecutionStage?)null;
        return new RunnerReply(operation.ToString("N"), "Running", Stage: stage);
    }

    internal static async Task RecordStageAsync(string directory, ExecutionStage stage, CancellationToken ct)
    {
        var temporary = Path.Combine(directory, "stage.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, PortalJson.Encode(stage), ct);
            File.Move(temporary, Path.Combine(directory, "stage.json"), overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public IEnumerable<string> Pending() =>
        Directory.EnumerateFiles(paths.Root, Accepted, SearchOption.AllDirectories)
            .Where(file => !File.Exists(Path.Combine(Path.GetDirectoryName(file)!, Result)));

    public async Task FinishAsync(string directory, RunnerReply reply, CancellationToken ct) =>
        await CreateOnceAsync(Path.Combine(directory, Result), PortalJson.Encode(reply), ct);

    public static async Task<bool> CreateOnceAsync(string file, string contents, CancellationToken ct)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, contents, ct);
            File.Move(temporary, file, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(file)) { return false; }
        finally { File.Delete(temporary); }
    }
}

public sealed class JobExecutor(JobJournal journal, ImageOperations operations, ILogger<JobExecutor> logger,
    VerificationGate? verificationGate = null, PresetJobs? presets = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var job in journal.Pending())
            {
                stoppingToken.ThrowIfCancellationRequested();
                try { await ExecuteJobAsync(job, stoppingToken); }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Could not process a runner journal entry.");
                }
            }
        }
    }

    internal async Task ExecuteJobAsync(string file, CancellationToken stoppingToken)
    {
        var directory = Path.GetDirectoryName(file)!;
        var isPreset = Directory.GetParent(directory)?.Name == "preset-builds";
        var execution = Path.GetFileName(directory);
        if (!await JobJournal.CreateOnceAsync(Path.Combine(directory, "started.json"),
                PortalJson.Encode(DateTime.UtcNow), stoppingToken))
        {
            await journal.FinishAsync(directory, new RunnerReply(execution, "Failed",
                Error: "The runner restarted during this operation. Request a new plan and attempt."), stoppingToken);
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        RunnerReply result;
        ExecutionStage? lastStage = null;
        async Task ReportStageAsync(ExecutionStage stage, CancellationToken ct)
        {
            await JobJournal.RecordStageAsync(directory, stage, ct);
            lastStage = stage;
            if (stage == ExecutionStage.VerifyingImage && verificationGate is not null)
                await verificationGate.WaitAsync(ct);
        }

        try
        {
            var request = await File.ReadAllTextAsync(file, deadline.Token);
            var output = isPreset
                ? await (presets ?? throw new InvalidOperationException("Preset builds are unavailable."))
                    .ExecuteAsync(request, directory, ReportStageAsync, deadline.Token)
                : await operations.ExecuteAsync(PortalJson.Decode<OperationInput>(request), directory, ReportStageAsync, deadline.Token);
            result = new RunnerReply(execution, "Succeeded", output, Stage: lastStage);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Runner operation {Id} failed.", execution);
            await File.AppendAllTextAsync(Path.Combine(directory, "build.log"), exception.Message + Environment.NewLine, stoppingToken);
            result = new RunnerReply(execution, "Failed", Error: "The runner operation failed. See its build log.", Stage: lastStage);
        }
        await journal.FinishAsync(directory, result, stoppingToken);
    }
}

public sealed class VerificationGate(string path)
{
    internal async Task WaitAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (!File.Exists(path)) await timer.WaitForNextTickAsync(ct);
    }
}
