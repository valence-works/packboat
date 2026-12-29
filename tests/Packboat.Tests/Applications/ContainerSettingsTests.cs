using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ContainerSettingsTests
{
    private static readonly ContainerSettings Settings =
        new("unless-stopped", "mongodb", "USER", "PASSWORD", new("mongo-data", "/data/db", Guid.NewGuid(), "New"));

    [Fact]
    public void Matches_only_the_declared_variables()
    {
        Check(Settings.IsValid() && Settings.Matches([new("USER", "admin"), new("PASSWORD", "local-example", true)]));
        Check(!Settings.Matches([new("USER", "admin"), new("PASSWORD", "line1\nline2", true)]));
        Check(!Settings.Matches([new("USER", "admin"), new("PASSWORD", "", true)]));
        Check(!Settings.Matches([new("USER", "admin"), new("USER", "other", true)]));
    }

    [Fact]
    public void Rejects_values_that_could_change_the_docker_command()
    {
        Check(!(Settings with { Restart = "invalid" }).IsValid() && !(Settings with { User = "--privileged" }).IsValid());
        Check(!ContainerSettings.ValidVolumeName("../data"));
        foreach (var mount in new[] { "/other/../data", "/proc/sys", "/data,source=x", "/" })
            Check(!ContainerSettings.ValidMount(mount), mount);
    }

    [Fact]
    public void Volume_names_differ_between_organizations() =>
        Check(ContainerVolume.DockerName(Guid.NewGuid(), "data") != ContainerVolume.DockerName(Guid.NewGuid(), "data"));

    [Fact]
    public void Reviewed_settings_with_the_same_command_are_equal()
    {
        var started = Settings with { Command = StartCommand.Encode(["sh", "-c", "exec server"]) };
        Check(started.IsValid() && started == PortalJson.Decode<ContainerSettings>(PortalJson.Encode(started)) && started != Settings);
        Assert.Equal(["sh", "-c", "exec server"], StartCommand.Decode(started.Command));
        Check(!(Settings with { Command = "[]" }).IsValid() && !(Settings with { Command = StartCommand.Encode(["sh", "a\nb"]) }).IsValid());
        Assert.All(["{", "null", "{}", "\"sh\"", "[1]", ""], text => Assert.False((Settings with { Command = text }).IsValid()));
        Assert.DoesNotContain("command", PortalJson.Encode(Settings), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dependent_service_needs_its_own_name_and_a_provider()
    {
        var service = Settings with { ServiceName = "notes-2", Dependency = new("db", Guid.NewGuid()) };
        Check(service.IsValid() && !(service with { ServiceName = null }).IsValid() && !(service with { ServiceName = "db" }).IsValid());
        Check(!(service with { Dependency = new("db", Guid.Empty) }).IsValid());
    }

    [Theory]
    [InlineData("")]
    [InlineData("../db")]
    [InlineData("other/db")]
    [InlineData("DB")]
    [InlineData("localhost")]
    [InlineData("-db")]
    [InlineData("db-")]
    [InlineData("a.b")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 49 characters
    public void Rejects_invalid_service_names(string name) => Check(!ContainerSettings.ValidService(name));
}
