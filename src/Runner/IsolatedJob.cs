using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class IsolatedJob
{
    public static async Task<int> RunAsync(string workspace, string inputFile)
    {
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        Console.CancelKeyPress += Cancel;
        try
        {
            var input = PortalJson.Decode<OperationInput>(await File.ReadAllTextAsync(inputFile, ct));
            if (input.Kind is not (OperationKind.Plan or OperationKind.Build) || !RunnerRequest.IsValid(input))
            {
                Console.Error.WriteLine("Supply valid inputs for a plan or build operation.");
                return 2;
            }

            var paths = new ArtifactPaths(workspace);
            var journal = new JobJournal(paths);
            var directory = Directory.CreateDirectory(journal.DirectoryFor(input.OrganizationId, input.ProjectId, input.OperationId));
            using var executionLock = new FileStream(Path.Combine(directory.FullName, ".execution.lock"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var job = await journal.AcceptAsync(input, ct);
            if (job.State is "Accepted" or "Running")
            {
                using var loggerFactory = LoggerFactory.Create(logging => logging.AddSimpleConsole());
                var executor = new JobExecutor(journal, new ImageOperations(paths, null, new RivetlineBuildProvider()), loggerFactory.CreateLogger<JobExecutor>());
                await executor.ExecuteJobAsync(JobJournal.AcceptedFile(directory.FullName), ct);
                job = (await journal.ReadAsync(directory.FullName, input.OperationId, ct))!;
            }
            Console.WriteLine(job.State);
            return job.State == "Succeeded" ? 0 : 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }

        void Cancel(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }
    }
}
