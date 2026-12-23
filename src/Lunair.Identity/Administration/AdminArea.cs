using System.Security.Claims;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Administration;

/// <summary>Who may open the Admin area: administrators who used two-factor for the current sign-in.</summary>
public static class AdminArea
{
    public const string Name = "Admin";
    public const string Role = "Admin";
    public const string Policy = "Admin";

    public static IServiceCollection AddAdminArea(this IServiceCollection services)
    {
        services.AddScoped<ActivityLog>();
        services.AddScoped<IAuthorizationHandler, AdministratorHandler>();
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new AdministratorRequirement()));

        // Covers every page in the area, so a new page can't be left open by accident.
        services.AddRazorPages(options => options.Conventions.AuthorizeAreaFolder(Name, "/", Policy));

        // Identity rebuilds the session's claims every 30 minutes and drops how the user signed in.
        // Without this, administrators would lose access until they sign in again.
        services.Configure<SecurityStampValidatorOptions>(options => options.OnRefreshingPrincipal = context =>
        {
            if (context is { CurrentPrincipal: { } current, NewPrincipal.Identity: ClaimsIdentity refreshed }
                && !refreshed.HasClaim(claim => claim.Type == Claims.AuthenticationMethodReference))
            {
                refreshed.AddClaims(current.FindAll(Claims.AuthenticationMethodReference));
            }

            return Task.CompletedTask;
        });

        return services;
    }

    private sealed class AdministratorRequirement : IAuthorizationRequirement;

    /// <summary>
    /// Checks the database on every request instead of trusting the session, so removing the role,
    /// locking the account or signing it out everywhere takes effect immediately.
    /// </summary>
    private sealed class AdministratorHandler(
        SignInManager<ApplicationUser> signIn, UserManager<ApplicationUser> users)
        : AuthorizationHandler<AdministratorRequirement>
    {
        protected override async Task HandleRequirementAsync(
            AuthorizationHandlerContext context, AdministratorRequirement requirement)
        {
            if (context.User.HasClaim(Claims.AuthenticationMethodReference, "mfa")
                && await signIn.ValidateSecurityStampAsync(context.User) is { TwoFactorEnabled: true } user
                && !await users.IsLockedOutAsync(user)
                && await users.IsInRoleAsync(user, Role))
            {
                context.Succeed(requirement);
            }
        }
    }
}
