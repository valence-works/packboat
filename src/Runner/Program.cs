using Nuplane.Portal.Runner;

if (args is ["--execute-job", var workspace, var inputFile])
{
    Environment.ExitCode = await IsolatedJob.RunAsync(workspace, inputFile);
    return;
}

RunnerApplication.Create(args).Run();
