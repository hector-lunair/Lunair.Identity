using System.Globalization;
using System.Security.Claims;
using Lunair.Identity.Areas.Identity;
using Lunair.Identity.Data;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Lunair.Identity.Controllers;

/// <summary>
/// OpenID Connect endpoints. Adapted from OpenIddict's official "Velusia" sample.
/// Logout lives in Pages/Connect/Logout.cshtml because it needs a confirmation page.
/// </summary>
public class AuthorizationController(
    IOpenIddictApplicationManager applicationManager,
    IOpenIddictScopeManager scopeManager,
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    ITempDataDictionaryFactory tempDataFactory,
    TimeProvider timeProvider) : ControllerBase
{
    private const string LoginPromptedKey = "LoginPrompted";

    [HttpGet("~/connect/authorize"), HttpPost("~/connect/authorize"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> Authorize()
    {
        var request = GetOpenIddictRequest();
        if (!string.IsNullOrEmpty(request.Request))
        {
            return Error(Errors.RequestNotSupported, "The 'request' parameter is not supported.");
        }

        var tempData = tempDataFactory.GetTempData(HttpContext);

        var result = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // Also refuses sessions that were signed out everywhere, or whose account is locked.
        var user = result.Succeeded ? await signInManager.ValidateSecurityStampAsync(result.Principal) : null;
        if (user is not null && await userManager.IsLockedOutAsync(user))
        {
            user = null;
        }

        var returnUrl = Request.PathBase + Request.Path + QueryString.Create(
            Request.HasFormContentType ? Request.Form : Request.Query);

        // Stops prompt=login from redirecting to the login page forever. Always read the flag, because
        // reading clears it, and only honor it for the same request, so an older login can't be reused.
        // The login must also be newer than the prompt: coming back without logging in doesn't count.
        var signedInAt = result.Properties?.GetSignInTime();
        var loggedInAgain = tempData[LoginPromptedKey] is string prompt
            && prompt.Split(' ', 2) is [var promptedAt, var promptedUrl]
            && promptedUrl == returnUrl
            && long.TryParse(promptedAt, CultureInfo.InvariantCulture, out var promptedTicks)
            && signedInAt?.UtcTicks >= promptedTicks;
        var mustLogInAgain = RequiresFreshLogin(request, signedInAt) && !loggedInAgain;

        if (user is null || mustLogInAgain)
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Error(Errors.LoginRequired, "The user is not logged in.");
            }

            tempData[LoginPromptedKey] = string.Create(
                CultureInfo.InvariantCulture, $"{timeProvider.GetUtcNow().UtcTicks} {returnUrl}");

            return Challenge(
                new AuthenticationProperties { RedirectUri = returnUrl },
                IdentityConstants.ApplicationScheme);
        }

        if (!await signInManager.CanSignInAsync(user))
        {
            return Error(Errors.AccessDenied, "The user is not allowed to sign in.");
        }

        var application = await applicationManager.FindByClientIdAsync(request.ClientId!)
            ?? throw new InvalidOperationException("The client application cannot be found.");

        // Only first-party apps are supported. Third-party apps need a consent page first.
        if (!await applicationManager.HasConsentTypeAsync(application, ConsentTypes.Implicit))
        {
            return Error(Errors.ConsentRequired, "This client requires user consent, which is not supported.");
        }

        var identity = new ClaimsIdentity(
            TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);

        identity.SetScopes(request.GetScopes());
        if (signedInAt is { } time)
        {
            // Refreshed tokens keep this claim, because refreshing isn't signing in.
            identity.SetClaim(Claims.AuthenticationTime, time.ToUnixTimeSeconds());
        }

        return await IssueTokensAsync(identity, user);
    }

    [HttpPost("~/connect/token"), IgnoreAntiforgeryToken, Produces("application/json")]
    public async Task<IActionResult> Exchange()
    {
        var request = GetOpenIddictRequest();
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            throw new InvalidOperationException("The specified grant type is not supported.");
        }

        // OpenIddict has already validated the authorization code or refresh token.
        var result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal
            ?? throw new InvalidOperationException("The token principal cannot be retrieved.");

        var user = await userManager.FindByIdAsync(principal.GetClaim(Claims.Subject)!);
        if (user is null || !await signInManager.CanSignInAsync(user) || await userManager.IsLockedOutAsync(user))
        {
            return Error(Errors.InvalidGrant, "The user can no longer sign in.");
        }

        principal.SetScopes(await GetAllowedScopesAsync(request.ClientId!, principal.GetScopes()));
        // OpenIddict copies these from the old token when the new one has none, so an app would
        // keep its last API. They are set again below, from the scopes.
        principal.SetResources(Array.Empty<string>());

        var identity = new ClaimsIdentity(principal.Claims,
            TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);

        return await IssueTokensAsync(identity, user);
    }

    // An administrator may have taken a scope away from the app since the person signed in.
    // OpenIddict only checks the scopes of new sign-ins.
    private async Task<List<string>> GetAllowedScopesAsync(string clientId, IEnumerable<string> scopes)
    {
        var application = await applicationManager.FindByClientIdAsync(clientId)
            ?? throw new InvalidOperationException("The client application cannot be found.");

        var allowed = new List<string>();
        foreach (var scope in scopes)
        {
            if (scope is Scopes.OpenId or Scopes.OfflineAccess
                || await applicationManager.HasPermissionAsync(application, Permissions.Prefixes.Scope + scope))
            {
                allowed.Add(scope);
            }
        }

        return allowed;
    }

    [Authorize(AuthenticationSchemes = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)]
    [HttpGet("~/connect/userinfo"), HttpPost("~/connect/userinfo"), IgnoreAntiforgeryToken, Produces("application/json")]
    public async Task<IActionResult> UserInfo()
    {
        var user = await userManager.FindByIdAsync(User.GetClaim(Claims.Subject)!);
        if (user is null)
        {
            return Error(Errors.InvalidToken, "The account no longer exists.");
        }

        var claims = new Dictionary<string, object?>
        {
            [Claims.Subject] = await userManager.GetUserIdAsync(user)
        };

        if (User.HasScope(Scopes.Profile))
        {
            claims[Claims.Name] = await userManager.GetUserNameAsync(user);
            claims[Claims.PreferredUsername] = await userManager.GetUserNameAsync(user);
        }

        if (User.HasScope(Scopes.Email))
        {
            claims[Claims.Email] = await userManager.GetEmailAsync(user);
            claims[Claims.EmailVerified] = await userManager.IsEmailConfirmedAsync(user);
        }

        if (User.HasScope(Scopes.Roles))
        {
            claims[Claims.Role] = await userManager.GetRolesAsync(user);
        }

        return Ok(claims);
    }

    // Reloads the user's claims and the scopes' APIs each time, so a refresh picks up any changes.
    private async Task<IActionResult> IssueTokensAsync(ClaimsIdentity identity, ApplicationUser user)
    {
        identity.SetResources(await scopeManager.ListResourcesAsync(identity.GetScopes()).ToListAsync());
        identity.SetClaim(Claims.Subject, await userManager.GetUserIdAsync(user))
                .SetClaim(Claims.Email, await userManager.GetEmailAsync(user))
                .SetClaim(Claims.Name, await userManager.GetUserNameAsync(user))
                .SetClaim(Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
                .SetClaims(Claims.Role, [.. await userManager.GetRolesAsync(user)]);

        identity.SetDestinations(GetDestinations);

        return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Claims are left out of tokens unless they are given a destination.
    private static IEnumerable<string> GetDestinations(Claim claim)
    {
        if (claim.Type == Claims.AuthenticationTime)
        {
            return [Destinations.IdentityToken];
        }

        var scope = claim.Type switch
        {
            Claims.Name or Claims.PreferredUsername => Scopes.Profile,
            Claims.Email => Scopes.Email,
            Claims.Role => Scopes.Roles,
            _ => null
        };

        if (scope is null)
        {
            return claim.Type == Claims.Subject ? [Destinations.AccessToken, Destinations.IdentityToken] : [];
        }

        // Roles always reach the APIs. Personal data only does when its scope was granted.
        if (claim.Subject!.HasScope(scope))
        {
            return [Destinations.AccessToken, Destinations.IdentityToken];
        }

        return claim.Type == Claims.Role ? [Destinations.AccessToken] : [];
    }

    // With max_age, a session whose sign-in time is unknown is treated as too old.
    private bool RequiresFreshLogin(OpenIddictRequest request, DateTimeOffset? signedInAt) =>
        request.HasPromptValue(PromptValues.Login) ||
        request.MaxAge is 0 ||
        (request.MaxAge is { } maxAge &&
         !(timeProvider.GetUtcNow() - signedInAt <= TimeSpan.FromSeconds(maxAge)));

    private OpenIddictRequest GetOpenIddictRequest() =>
        HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

    private ForbidResult Error(string error, string description) => Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
        }),
        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
}
