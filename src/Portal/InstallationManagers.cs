using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Lets people manage the installation when the server's configuration names them, or when a role in one of their organizations allows it.</summary>
internal sealed class InstallationManagers(IConfiguration configuration, PortalDb db) : AuthorizationHandler<InstallationManagers.Required>
{
    internal sealed class Required : IAuthorizationRequirement;

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, Required requirement)
    {
        if (context.User.FindFirstValue("sub") is not { } subject) return;
        var named = configuration.GetSection("Identity:OperatorSubjects").Get<string[]>() ?? [];
        if (named.Contains(subject, StringComparer.Ordinal) || await OnboardingEndpoints.MembershipsFor(db, context.User).Allowed(Permission.InstallationManage).AnyAsync()) context.Succeed(requirement);
    }
}

internal static class InstallationManagersRegistration
{
    public static void AddInstallationManagers(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, InstallationManagers>();
        services.AddAuthorizationBuilder().AddPolicy(Permission.InstallationManage, policy => policy.RequireAuthenticatedUser().AddRequirements(new InstallationManagers.Required()));
    }
}
