using System.Text;
using Packboat.ThirdPartyNotices;

const string Usage = "Usage: ThirdPartyNotices <output file> [--packages <deps.json>] [--web <folder with package-lock.json and node_modules>] [--program <name>]...";
if (args.Length < 3 || args.Length % 2 == 0)
{
    Console.Error.WriteLine(Usage);
    return 1;
}
var components = new List<Component>();
try
{
    for (var i = 1; i < args.Length; i += 2)
        components.AddRange(args[i] switch
        {
            "--packages" => NuGetPackages.Read(args[i + 1], NuGetPackages.DefaultFolder),
            "--web" => WebPackages.Read(args[i + 1]),
            "--program" => [Programs.Find(args[i + 1])],
            _ => throw new NoticeException(Usage)
        });
    // The portal serves this file. Without the byte order mark, a browser shows the names wrongly.
    File.WriteAllText(args[0], Notices.Write(components), Encoding.UTF8);
}
catch (NoticeException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
Console.WriteLine($"Wrote the notices of {components.Count} components to {args[0]}.");
return 0;
