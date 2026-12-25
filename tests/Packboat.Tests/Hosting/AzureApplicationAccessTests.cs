using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

public sealed class AzureApplicationAccessTests
{
    [Theory]
    [InlineData("docker.io", false, true)]
    [InlineData("shop.azurecr.io", true, true)]
    [InlineData("registry.example.org", true, false)]
    [InlineData("127.0.0.1:5000", false, false)]
    public void Azure_can_only_pull_public_images_and_images_from_an_Azure_registry(string registry, bool signIn, bool expected) =>
        Assert.Equal(expected, Access(_ => throw new InvalidOperationException()).CanPull(registry, signIn));

    [Fact]
    public async Task A_failed_sign_in_gives_a_message_instead_of_the_reason()
    {
        var scope = new AzureCloudScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "test", "westeurope", null, false, null, null);
        var connection = new CloudConnection(Guid.NewGuid(), Guid.NewGuid(), "Test", "azure", scope);
        var error = await Assert.ThrowsAsync<HostedTargetException>(() => Access(_ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) }, connection)
            .WriteSecretAsync(connection, new("/e", "d", "/n", "/l", "https://vault.example/", "/i", Guid.Empty), "key", "private-value", TestContext.Current.CancellationToken));
        Assert.StartsWith("Packboat could not sign in to the Key Vault", error.Message);
        Assert.DoesNotContain("private-value", error.ToString());
    }

    // A token file that doesn't exist makes the sign-in fail without a network.
    private static AzureApplicationAccess Access(Func<HttpRequestMessage, HttpResponseMessage> route, CloudConnection? connection = null) =>
        new(new(new RoutingHandler(route)), new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Cloud:Connections:{connection?.Id}:Azure:Authentication"] = "WorkloadIdentity", [$"Cloud:Connections:{connection?.Id}:Azure:TokenFilePath"] = "/missing/token"
        }).Build(), new HostingEnvironment()));
}
