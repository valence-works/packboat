using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// The last lines about every service of one rollout, in the order of their time. Several readers can add to it at once. When there are
/// too many, the oldest line of whoever says the most goes, so a talkative program doesn't push out what Azure or another copy says.
/// </summary>
/// <param name="since">When the rollout was asked for. Whatever is older belongs to something else.</param>
internal sealed partial class RolloutOutput(DateTime since)
{
    public const int Kept = 200, Longest = 1000;
    public DateTime Since => since;
    private readonly Lock gate = new();
    private readonly Dictionary<string, List<OutputLine>> services = [];
    private readonly HashSet<string> changed = [];
    private readonly Dictionary<(string Service, OutputSource Source, int? Copy), DateTime> gone = [];

    /// <summary>A line that is already there is not added again, because Azure repeats the last lines after every new connection.</summary>
    /// <param name="timed">Whether Azure said when it was. Otherwise only its text tells whether it is there already.</param>
    public void Add(string service, OutputLine line, bool timed = true)
    {
        var text = Unreadable().Replace(line.Text, "").TrimEnd();
        if (text.Length == 0 || line.AtUtc < since) return;
        line = line with { Text = text.Length > Longest ? text[..(Longest - 1)] + "…" : text };
        lock (gate)
        {
            if (!services.TryGetValue(service, out var lines)) services[service] = lines = [];
            if (!timed && lines.Exists(other => other with { AtUtc = line.AtUtc } == line)) return;
            // Azure repeats old lines too, and those must not come back.
            if (gone.TryGetValue((service, line.Source, line.Copy), out var last) && line.AtUtc < last) return;
            var at = lines.FindLastIndex(other => other.AtUtc <= line.AtUtc) + 1;
            for (var same = at; same > 0 && lines[same - 1].AtUtc == line.AtUtc; same--)
                if (lines[same - 1] == line) return;
            lines.Insert(at, line);
            if (lines.Count > Kept)
            {
                var most = lines.CountBy(other => (other.Source, other.Copy)).MaxBy(voice => voice.Value).Key;
                var oldest = lines.FindIndex(other => (other.Source, other.Copy) == most);
                gone[(service, most.Source, most.Copy)] = lines[oldest].AtUtc;
                lines.RemoveAt(oldest);
                if (oldest == at) return;
            }
            changed.Add(service);
        }
    }

    /// <summary>What changed since the last time.</summary>
    public (string Service, OutputLine[] Lines)[] Take()
    {
        lock (gate)
        {
            var taken = changed.Select(service => (service, services[service].ToArray())).ToArray();
            changed.Clear();
            return taken;
        }
    }

    /// <summary>Gives this service again the next time, because it could not be saved.</summary>
    public void Again(string service)
    {
        lock (gate) changed.Add(service);
    }

    // Colors for a terminal, and other characters that nobody can see.
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|[\p{Cc}-[\t]]")]
    private static partial Regex Unreadable();
}
