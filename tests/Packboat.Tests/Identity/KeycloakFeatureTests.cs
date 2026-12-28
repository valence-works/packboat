using CShells.Lifecycle;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Identity;
using Packboat.Tests.Support;

namespace Packboat.Tests.Identity;

public sealed class KeycloakFeatureTests
{
    [Theory, InlineData("true", true), InlineData("false", false)]
    public async Task Only_the_keycloak_module_makes_accounts(string enabled, bool makes)
    {
        await using var portal = new PortalHost { More = new() { ["CShells:Shells:api:Features:Keycloak"] = enabled } };
        var shell = await portal.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("api", TestContext.Current.CancellationToken);
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        Assert.Equal(makes, scope.ServiceProvider.GetService<IInvitationAccounts>() is not null);
    }
}
