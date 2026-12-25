using System.ComponentModel;
using System.Diagnostics;

namespace Packboat.Cli;

internal static class Shell
{
    /// <summary>Runs a program and returns its output. A failure becomes a message with what the program said.</summary>
    public static async Task<string> ReadAsync(string program, string[] arguments, string? folder = null, string? input = null, CancellationToken ct = default)
    {
        using var process = Start(program, arguments, folder, start =>
        {
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.RedirectStandardInput = true;
        });
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(input.AsMemory(), ct);
        process.StandardInput.Close();
        await WaitAsync(process, ct);
        return process.ExitCode == 0 ? await output : throw new CommandException($"{program} failed: {(await error).Trim()}");
    }

    /// <summary>Runs a program that reports its progress on the screen.</summary>
    public static async Task<bool> ShowAsync(string program, string[] arguments, string folder, CancellationToken ct)
    {
        using var process = Start(program, arguments, folder, _ => { });
        await WaitAsync(process, ct);
        return process.ExitCode == 0;
    }

    private static Process Start(string program, string[] arguments, string? folder, Action<ProcessStartInfo> configure)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = folder ?? "" };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Compose prefers these over .env.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("PACKBOAT_", StringComparison.Ordinal) || name.StartsWith("COMPOSE_", StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(name);
        configure(start);
        try { return Process.Start(start)!; }
        catch (Win32Exception) { throw new CommandException($"The program {program} is not installed on this server."); }
    }

    private static async Task WaitAsync(Process process, CancellationToken ct)
    {
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
