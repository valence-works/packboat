using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Packboat.Cli;

/// <summary>What Packboat found on the server, and whether that is enough.</summary>
internal sealed record Machine(string System, bool X64, int Processors, long MemoryMegabytes, long FreeDiskGigabytes, Version? Docker, Version? Compose, int[] TakenPorts)
{
    public static async Task<Machine> InspectAsync(string folder, IPEndPoint[] ports, CancellationToken ct) => new(
        OperatingSystem.IsLinux() ? RuntimeInformation.OSDescription : "", RuntimeInformation.OSArchitecture == Architecture.X64, Environment.ProcessorCount,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024), FreeDisk(folder),
        await VersionAsync(["version", "--format", "{{.Server.Version}}"], ct), await VersionAsync(["compose", "version", "--short"], ct),
        ports.Where(Taken).Select(port => port.Port).ToArray());

    public static long FreeDisk(string folder)
    {
        while (!Directory.Exists(folder)) folder = Path.GetDirectoryName(folder)!;
        return new DriveInfo(folder).AvailableFreeSpace / (1024 * 1024 * 1024);
    }

    /// <summary>What has to be solved first.</summary>
    public IEnumerable<string> Problems(int disk = 20)
    {
        if (System.Length == 0 || !X64) yield return "Packboat needs Linux on an x64 processor. Azure can't run images that are built on ARM.";
        if (Docker is null) yield return "Docker isn't installed or doesn't run. Follow https://docs.docker.com/engine/install/ubuntu/";
        // Before 28, other machines in the same network could sometimes reach the ports of containers without going through Caddy.
        else if (Docker < new Version(28, 0)) yield return $"Docker {Docker} is too old. Packboat needs version 28 or newer.";
        if (Docker is not null && (Compose is null || Compose < new Version(2, 24))) yield return "Docker Compose is missing or too old. Install the package docker-compose-plugin, version 2.24 or newer.";
        if (MemoryMegabytes < 3500) yield return $"This server has {MemoryMegabytes} MB of memory. Packboat needs at least 4 GB, and 8 GB is better.";
        if (FreeDiskGigabytes < disk) yield return $"This server has {FreeDiskGigabytes} GB of free disk space. Packboat needs at least {disk} GB for this, and an 80 GB disk is better.";
        foreach (var port in TakenPorts) yield return $"Another program uses port {port}. Stop it first. To see which one it is, run: sudo ss -ltnp 'sport = :{port}'";
    }

    /// <summary>What works, but not well.</summary>
    public IEnumerable<string> Warnings()
    {
        if (MemoryMegabytes is >= 3500 and < 7500) yield return $"{MemoryMegabytes} MB of memory is little. Building an image can be slow or fail. 8 GB is better.";
        if (Processors < 4) yield return $"{Processors} processor cores make building images slow. 4 is better.";
        if (FreeDiskGigabytes is >= 20 and < 60) yield return $"{FreeDiskGigabytes} GB of free disk space fills up after a few hundred builds. 80 GB is better.";
    }

    /// <summary>Puts this program where it can be found by name, also by the hourly backup.</summary>
    public static async Task InstallCommandAsync(CancellationToken ct)
    {
        const string path = "/usr/local/bin/packboat";
        // Under another name this isn't the released program.
        if (Environment.ProcessPath is not { } current || Path.GetFileName(current) != "packboat" || current == path) return;
        await Shell.ReadAsync("install", ["-m", "755", current, path + ".new"], ct: ct);
        File.Move(path + ".new", path, overwrite: true);
    }

    public static async Task<string> DockerGroupAsync(CancellationToken ct) => (await Shell.ReadAsync("stat", ["-c", "%g", "/var/run/docker.sock"], ct: ct)).Trim();

    private static async Task<Version?> VersionAsync(string[] arguments, CancellationToken ct)
    {
        try { return ParseVersion(await Shell.ReadAsync("docker", arguments, ct: ct)); }
        catch (CommandException) { return null; }
    }

    /// <summary>Distributions add their own text to a version, such as v2.40.3-desktop.1 or 28.2.2+dfsg.</summary>
    internal static Version? ParseVersion(string text) =>
        Version.TryParse(string.Concat(text.Trim().TrimStart('v').TakeWhile(letter => char.IsAsciiDigit(letter) || letter == '.')), out var version) ? version : null;

    private static bool Taken(IPEndPoint port)
    {
        try
        {
            using var listener = new TcpListener(port);
            listener.Start();
            return false;
        }
        catch (SocketException) { return true; }
    }
}
