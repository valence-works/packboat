using System.Runtime.InteropServices;

namespace Packboat.Cli;

/// <summary>Asks for what wasn't given as an option. Questions go to the error output, because a script can catch the other one.</summary>
internal static class Questions
{
    public static T Ask<T>(string? given, string option, string question, Func<string, T> read)
    {
        if (given is not null) return read(given);
        if (Console.IsInputRedirected) throw new CommandException($"Add {option}, because nobody can answer questions here.");
        using var _ = StopAtOnce();
        while (true)
        {
            Console.Error.Write(question + " ");
            var answer = Console.ReadLine() ?? throw new CommandException("Stopped.");
            try { return read(answer); }
            catch (CommandException error) { Console.Error.WriteLine(error.Message); }
        }
    }

    /// <summary>Reads something that nobody may see on the screen. A script supplies it in an environment variable.</summary>
    public static string Secret(string variable, string question, Func<string, string>? read = null)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } given) return read is null ? given.Trim() : read(given.Trim());
        if (Console.IsInputRedirected) throw new CommandException($"Set the environment variable {variable}, because nobody can answer questions here.");
        using var _ = StopAtOnce();
        while (true)
        {
            Console.Error.Write(question + " (not shown) ");
            var answer = new System.Text.StringBuilder();
            while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
                if (key.Key == ConsoleKey.Backspace) answer.Length = Math.Max(0, answer.Length - 1);
                else if (!char.IsControl(key.KeyChar)) answer.Append(key.KeyChar);
            Console.Error.WriteLine();
            if (answer.ToString().Trim() is not { Length: > 0 } secret) continue;
            if (read is null) return secret;
            try { return read(secret); }
            catch (CommandException error) { Console.Error.WriteLine(error.Message); }
        }
    }

    /// <summary>Ctrl+C normally gives a command the time to clean up. While it waits for an answer there is nothing to clean up, and reading can't be interrupted.</summary>
    private static PosixSignalRegistration StopAtOnce() => PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => Environment.Exit(130));

    public static string Text(string value) => value.Trim() is { Length: > 0 and <= 160 } text && !text.Any(char.IsControl) ? text
        : throw new CommandException("Enter a name of at most 160 characters.");
}
