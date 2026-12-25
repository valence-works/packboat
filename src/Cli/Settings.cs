using System.Collections;

namespace Packboat.Cli;

/// <summary>The .env file of an installation. Docker Compose reads it too, so it is the only place where the settings live.</summary>
internal sealed class Settings : IEnumerable<KeyValuePair<string, string>>
{
    private readonly SortedDictionary<string, string> values = new(StringComparer.Ordinal);

    public string this[string name]
    {
        get => values.TryGetValue(name, out var value) ? value : throw new CommandException($"The setting {name} is missing from .env.");
        // Compose gives these characters a meaning of their own.
        set => values[name] = value.All(letter => char.IsAsciiLetterOrDigit(letter) || "-_.:/+=@?&%~,".Contains(letter)) ? value
            : throw new CommandException($"The value of {name} contains a character that .env can't hold.");
    }

    public bool Has(string name) => values.ContainsKey(name);

    public string? Find(string name) => values.GetValueOrDefault(name);

    public void Remove(string name) => values.Remove(name);

    /// <summary>Keeps the value that is there, because the data on this server was made with it.</summary>
    public void Add(string name, Func<string> value)
    {
        if (!Has(name)) this[name] = value();
    }

    public static Settings Parse(string text)
    {
        var settings = new Settings();
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0) throw new CommandException("The file .env has a line without a setting.");
            settings[line[..separator]] = line[(separator + 1)..];
        }
        return settings;
    }

    public override string ToString() => "# Written by the packboat command. Keep this file secret: whoever has it controls Packboat.\n" +
        string.Concat(values.Select(setting => $"{setting.Key}={setting.Value}\n"));

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
