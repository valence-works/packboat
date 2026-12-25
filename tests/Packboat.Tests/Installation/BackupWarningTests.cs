using Microsoft.Extensions.Configuration;
using Nuplane.Portal;

namespace Packboat.Tests.Installation;

public sealed class BackupWarningTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private readonly string file = Path.GetTempFileName();

    public void Dispose() => File.Delete(file);

    [Theory]
    [InlineData("""{"place":"azure:account/backups","lastUtc":"2026-12-25T11:00:00Z"}""", null)]
    [InlineData("""{"place":"azure:account/backups","lastUtc":"2026-12-24T11:00:00Z"}""", "from 24 December 2026, 11:00 UTC")]
    [InlineData("""{"place":"azure:account/backups","lastUtc":null}""", "never worked")]
    [InlineData("""{"place":"azure:account/backups","lastUtc":"2026-12-25T11:00:00Z","damaged":true}""", "check of the backups")]
    [InlineData("half a fi", "no backup")]
    public async Task An_owner_hears_when_the_backup_is_missing_or_old(string state, string? warning)
    {
        await File.WriteAllTextAsync(file, state, TestContext.Current.CancellationToken);
        var said = await ReadAsync(file);
        if (warning is null) Assert.Null(said);
        else Assert.Contains(warning, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_packboat_command_there_is_nothing_to_warn_about() => Assert.Null(await ReadAsync(null));

    [Fact]
    public async Task Without_a_place_there_is_no_backup() => Assert.Contains("no backup", await ReadAsync(file + ".missing"), StringComparison.Ordinal);

    private static Task<string?> ReadAsync(string? file) =>
        new BackupWarning(new ConfigurationBuilder().AddInMemoryCollection([new("Portal:BackupStatus", file)]).Build(), new FixedClock()).ReadAsync(TestContext.Current.CancellationToken);

    private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}
