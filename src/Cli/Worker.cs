namespace Packboat.Cli;

/// <summary>Turns the worker off for a moment, but never in the middle of a deployment. A deployment that is cut off can need repair by hand.</summary>
internal sealed class Worker(Compose compose)
{
    private bool stopping;

    /// <summary>Waits for a deployment that is going on, and then stops the worker.</summary>
    public async Task StopAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(90);
        for (var said = false; ; said = true)
        {
            if (!await IsDeployingAsync(ct))
            {
                stopping = true;
                await compose.StopAsync(ct, "worker");
                if (!await IsDeployingAsync(ct)) return;
                // One started just before the stop. The worker continues it.
                await ResumeAsync();
            }
            if (DateTime.UtcNow > deadline) throw new CommandException("A deployment has been going on for more than 90 minutes. Try again when it is done.");
            if (!said) Console.WriteLine("Waiting for a deployment to finish.");
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }

    /// <summary>Makes sure that the worker runs, also after Ctrl+C and when an earlier command left it off. It never interrupts a worker that this command didn't stop.</summary>
    public async Task ResumeAsync()
    {
        // Docker can still be busy stopping it after Ctrl+C, and would do nothing then.
        if (stopping) await compose.StopAsync(CancellationToken.None, "worker");
        stopping = false;
        // It doesn't wait for the other services, because the worker worked with them before.
        await compose.RunAsync(CancellationToken.None, null, "up", "--detach", "--no-deps", "worker");
    }

    private async Task<bool> IsDeployingAsync(CancellationToken ct) => (await compose.ChangeDatabaseAsync("is-deploying", null, ct)).Trim() == "yes";
}
