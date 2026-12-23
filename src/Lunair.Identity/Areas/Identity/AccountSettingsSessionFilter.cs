using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Lunair.Identity.Areas.Identity;

/// <summary>
/// Refuses sessions that were signed out everywhere, and keeps the user signed in when they change
/// their own security settings. Identity ends every session after such a change, and some of its pages
/// don't renew the current one: setting up two-factor could sign people out before they saw their recovery codes.
/// </summary>
public sealed class AccountSettingsSessionFilter(SignInManager<ApplicationUser> signInManager) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        if (await signInManager.ValidateSecurityStampAsync(context.HttpContext.User) is not { } user)
        {
            await signInManager.SignOutAsync();
            context.Result = new ChallengeResult(IdentityConstants.ApplicationScheme);
            return;
        }

        var stamp = user.SecurityStamp;
        var executed = await next();

        if (executed.Exception is null
            && await signInManager.UserManager.FindByIdAsync(user.Id) is { } current && current.SecurityStamp != stamp)
        {
            await signInManager.RefreshSignInAsync(current);
        }
    }
}
