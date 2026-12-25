using System.ComponentModel;
using System.Diagnostics;

namespace Packboat.Cli;

internal static class Shell
{
    /// <summary>Runs a program and returns its output. A failure becomes a message with what the program said.</summary>
    public static async Task<string> ReadAsync(string program, string[] arguments, string? folder = null, string? input = null, CancellationToken ct = default)
    {
        var result = await RunAsync(program, arguments, folder, input, null, ct);
        return result.ExitCode == 0 ? result.Output : throw new CommandException($"{program} failed: {result.Error.Trim()}");
    }

    /// <summary>Runs a program. Secrets go in its input or its environment, because everyone on a server can read arguments.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(string program, string[] arguments, string? folder, string? input,
        IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Start(program, arguments, folder, start =>
        {
            foreach (var (name, value) in environment ?? new Dictionary<string, string>()) start.Environment[name] = value;
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.RedirectStandardInput = true;
        });
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await WaitAsync(process, ct, input);
        return (process.ExitCode, await output, await error);
    }

    public static bool HasTerminal { get; set; } = true;

    /// <summary>Runs a program that reports its progress on the screen.</summary>
    public static async Task<bool> ShowAsync(string program, string[] arguments, string folder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!HasTerminal) return await RunAsync(program, arguments, folder, null, null, ct) is { ExitCode: 0 };
        using var process = Start(program, arguments, folder, _ => { });
        await WaitAsync(process, ct);
        return process.ExitCode == 0;
    }

    private static Process Start(string program, string[] arguments, string? folder, Action<ProcessStartInfo> configure)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = folder ?? "" };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Compose prefers these over .env.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("PACKBOAT_", StringComparison.Ordinal) && name != Installation.HomeVariable || name.StartsWith("COMPOSE_", StringComparison.Ordinal)).ToArray())
            start.Environment.Remove(name);
        // Someone can have Docker on another server selected, while everything here is about this server.
        foreach (var name in new[] { "DOCKER_CONTEXT", "DOCKER_TLS", "DOCKER_TLS_VERIFY", "DOCKER_CERT_PATH" }) start.Environment.Remove(name);
        start.Environment["DOCKER_HOST"] = "unix:///var/run/docker.sock";
        configure(start);
        try { return Process.Start(start)!; }
        catch (Win32Exception) { throw new CommandException($"The program {program} is not installed on this server."); }
    }

    private static async Task WaitAsync(Process process, CancellationToken ct, string? input = null)
    {
        try
        {
            if (process.StartInfo.RedirectStandardInput)
            {
                // A program that refuses to start doesn't read its input. What it says then explains more than the broken pipe.
                try
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), ct);
                    process.StandardInput.Close();
                }
                catch (IOException) { }
            }
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
