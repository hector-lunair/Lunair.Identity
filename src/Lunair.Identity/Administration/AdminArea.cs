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
    public const string Role = "Administrator";
    public const string Policy = "Admin";

    /// <summary>Lets administrators in without two-factor, for local testing. Ignored outside Development.</summary>
    public const string SkipTwoFactorSetting = "Admin:SkipTwoFactor";

    public static IServiceCollection AddAdminArea(this IServiceCollection services)
    {
        services.AddScoped<ActivityLog>();
        services.AddScoped<SignInHistory>();
        services.AddScoped<UserAdministration>();
        services.AddScoped<RoleAdministration>();
        services.AddScoped<ScopeAdministration>();
        services.AddScoped<ClientAppAdministration>();
        services.AddScoped<IAuthorizationHandler, AdministratorHandler>();
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new AdministratorRequirement()));

        // Covers every page in the area, so a new page can't be left open by accident.
        services.AddRazorPages(options => options.Conventions.AuthorizeAreaFolder(Name, "/", Policy));

        services.Configure<SecurityStampValidatorOptions>(options =>
        {
            // Identity checks the session every 30 minutes, which rebuilds its claims and drops how the
            // user signed in. Without this, administrators would lose access until they sign in again.
            options.OnRefreshingPrincipal = context =>
            {
                if (context is { CurrentPrincipal: { } current, NewPrincipal.Identity: ClaimsIdentity refreshed }
                    && !refreshed.HasClaim(claim => claim.Type == Claims.AuthenticationMethodReference))
                {
                    refreshed.AddClaims(current.FindAll(Claims.AuthenticationMethodReference));
                }

                return Task.CompletedTask;
            };
        });

        return services;
    }

    private sealed class AdministratorRequirement : IAuthorizationRequirement;

    /// <summary>
    /// Checks the database on every request instead of trusting the session, so removing the role,
    /// locking the account or signing it out everywhere takes effect immediately.
    /// </summary>
    private sealed class AdministratorHandler(
        SignInManager<ApplicationUser> signIn, UserManager<ApplicationUser> users,
        IHostEnvironment environment, IConfiguration configuration)
        : AuthorizationHandler<AdministratorRequirement>
    {
        protected override async Task HandleRequirementAsync(
            AuthorizationHandlerContext context, AdministratorRequirement requirement)
        {
            var skipsTwoFactor = environment.IsDevelopment() && configuration.GetValue<bool>(SkipTwoFactorSetting);
            if ((skipsTwoFactor || context.User.HasClaim(Claims.AuthenticationMethodReference, "mfa"))
                && await signIn.ValidateSecurityStampAsync(context.User) is { } user
                && (skipsTwoFactor || user.TwoFactorEnabled)
                && !await users.IsLockedOutAsync(user)
                && await users.IsInRoleAsync(user, Role))
            {
                context.Succeed(requirement);
            }
        }
    }
}
