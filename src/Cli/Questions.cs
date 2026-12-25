namespace Packboat.Cli;

/// <summary>Asks for what wasn't given as an option.</summary>
internal static class Questions
{
    public static T Ask<T>(string? given, string option, string question, Func<string, T> read)
    {
        if (given is not null) return read(given);
        if (Console.IsInputRedirected) throw new CommandException($"Add {option}, because nobody can answer questions here.");
        while (true)
        {
            Console.Write(question + " ");
            var answer = Console.ReadLine() ?? throw new CommandException("Stopped.");
            try { return read(answer); }
            catch (CommandException error) { Console.WriteLine(error.Message); }
        }
    }

    public static string Text(string value) => value.Trim() is { Length: > 0 and <= 160 } text && !text.Any(char.IsControl) ? text
        : throw new CommandException("Enter a name of at most 160 characters.");
}
