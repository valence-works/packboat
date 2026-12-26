namespace Packboat.Cli;

/// <summary>
/// Chooses who can open new files and folders. What they get by themselves differs per server: on a strict one, the services can't read their settings,
/// and on a loose one everyone can change them.
/// </summary>
internal static class NewFiles
{
    private const UnixFileMode Everyone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>Writes a file that everyone can read and only root can change.</summary>
    public static async Task WriteAsync(string file, string text, CancellationToken ct)
    {
        await using (var stream = new FileStream(file, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = Everyone }))
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), ct);
        // On a strict server it still got less.
        File.SetUnixFileMode(file, Everyone);
    }

    /// <summary>Creates a folder that only root can open, or closes one that exists.</summary>
    public static void CreateFolder(string folder)
    {
        const UnixFileMode root = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(folder, root);
        File.SetUnixFileMode(folder, root);
    }
}
