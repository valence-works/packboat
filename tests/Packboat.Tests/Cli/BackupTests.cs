using System.Text.Json;
using Packboat.Cli;

namespace Packboat.Tests.Cli;

public sealed class BackupTests
{
    [Theory]
    [InlineData("azure:shopbackups/packboat", "azure:packboat:/", "AZURE_ACCOUNT_KEY")]
    [InlineData("s3:https://s3.eu-central-1.amazonaws.com/packboat/production", "s3:https://s3.eu-central-1.amazonaws.com/packboat/production", "AWS_SECRET_ACCESS_KEY")]
    [InlineData("sftp:packboat@nas.example.com:/backups", "sftp:packboat@nas.example.com:/backups", null)]
    [InlineData("sftp://packboat@nas.example.com:2222//backups", "sftp://packboat@nas.example.com:2222//backups", null)]
    public void Each_place_gets_its_own_sign_in(string address, string repository, string? secret)
    {
        var environment = new BackupPlace(address, "user", "secret").Environment("recovery-key");
        Assert.Equal((repository, "recovery-key"), (environment["RESTIC_REPOSITORY"], environment["RESTIC_PASSWORD"]));
        Assert.Equal(secret is null ? 2 : 4, environment.Count);
        if (secret is not null) Assert.Equal("secret", environment[secret]);
    }

    [Theory]
    [InlineData("/mnt/backups")]
    [InlineData("azure:shopbackups")]
    [InlineData("s3:bucket")]
    [InlineData("s3:http://storage.example.com/packboat")]
    [InlineData("s3:http://localhost.example.com/packboat")]
    [InlineData("sftp:nas.example.com")]
    [InlineData("sftp:-Fconfig@nas:/backups")]
    [InlineData("")]
    public void Anything_else_is_not_a_place(string address) =>
        Assert.Contains("is not a place for backups", Assert.Throws<CommandException>(() => BackupPlace.Ask(address, "user")).Message, StringComparison.Ordinal);

    [Fact]
    public void A_place_survives_a_round_trip_through_the_settings()
    {
        var settings = new Packboat.Cli.Settings();
        var place = new BackupPlace("azure:shopbackups/packboat", "shopbackups", Secrets.Key());
        place.Save(settings);
        Assert.Equal(place, BackupPlace.From(Packboat.Cli.Settings.Parse(settings.ToString())));
    }

    [Fact]
    public void The_recovery_sheet_has_everything_that_a_restore_asks_for()
    {
        var sheet = new BackupPlace("s3:https://storage.example.com/packboat", "key-id", "key-secret").RecoverySheet("recovery-key");
        foreach (var part in new[] { "s3:https://storage.example.com/packboat", "key-id", "key-secret", "recovery-key" }) Assert.Contains(part, sheet, StringComparison.Ordinal);
    }

    [Fact]
    public void The_newest_backup_is_restored_unless_someone_names_another()
    {
        var backups = JsonSerializer.Deserialize<Snapshot[]>("""
            [{"id":"aaaa1111aaaa","time":"2026-12-24T10:00:00.123456789+01:00","tags":["packboat-0.1.0"]},{"id":"bbbb2222bbbb","time":"2026-12-25T10:00:00Z","tags":["packboat-0.2.0"]}]
            """)!;
        Assert.Equal("0.2.0", RestoreCommand.Choose(backups, null).Version);
        Assert.Equal("0.1.0", RestoreCommand.Choose(backups, "aaaa1111").Version);
        Assert.Contains("bbbb2222  2026-12-25 10:00", Assert.Throws<CommandException>(() => RestoreCommand.Choose(backups, "cccc")).Message, StringComparison.Ordinal);
        Assert.Throws<CommandException>(() => RestoreCommand.Choose([], null));
    }

    [Fact]
    public void Says_why_the_backup_server_cannot_be_reached()
    {
        const string end = "subprocess ssh: Authorized users only\nFatal: unable to open repository at sftp://a@b//c: unable to start the sftp session, error: unexpected EOF\n";
        Assert.Equal("Connection refused", Restic.Last(Restic.WithSsh(["Connection refused"], end)));
        Assert.Equal("a@b: Permission denied (publickey).", Restic.Last(Restic.WithSsh(["Warning: Permanently added 'b'", "a@b: Permission denied (publickey)."], end)));
        // A warning is no reason.
        foreach (var said in new string[][] { [], ["Warning: Permanently added 'b'"] }) Assert.StartsWith("Fatal: unable to open repository", Restic.Last(Restic.WithSsh(said, end)));
        Assert.Equal("Fatal: wrong", Restic.Last("Load failed, retrying\nFatal: wrong\n"));
    }

    [Fact]
    public void Choosing_no_backups_forgets_the_earlier_place_but_not_the_key()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var installation = new Packboat.Cli.Installation(folder.FullName, new());
            new BackupPlace("s3:https://storage.example.com/packboat", "key-id", "key-secret").Save(installation.Settings);
            var key = installation.Settings["PACKBOAT_BACKUP_KEY"];

            new Backup(installation).Forget();

            Assert.Null(new Backup(installation).Place);
            Assert.Equal(key, installation.Settings["PACKBOAT_BACKUP_KEY"]);
            Assert.DoesNotContain("key-secret", File.ReadAllText(Path.Combine(folder.FullName, Packboat.Cli.Installation.SettingsFile)), StringComparison.Ordinal);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void A_place_without_a_recent_backup_is_a_problem()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var installation = new Packboat.Cli.Installation(folder.FullName, new());
            var backup = new Backup(installation);
            Assert.True(backup.Works, "Someone who chose to have no backups already got a warning.");

            new BackupPlace("s3:https://storage.example.com/packboat", "key-id", "key-secret").Save(installation.Settings);
            Assert.False(backup.Works);

            Backup.CreateFolders(folder.FullName);
            foreach (var (status, works) in new[] { (new BackupStatus("", DateTime.UtcNow, null), true), (new("", DateTime.UtcNow.AddDays(-2), null), false), (new("", DateTime.UtcNow, null, Damaged: true), false) })
            {
                File.WriteAllText(Path.Combine(Backup.FolderIn(folder.FullName), "status", "status.json"), JsonSerializer.Serialize(status, JsonSerializerOptions.Web));
                Assert.Equal(works, backup.Works);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
