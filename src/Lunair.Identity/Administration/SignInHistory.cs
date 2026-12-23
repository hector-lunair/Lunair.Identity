using Lunair.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Lunair.Identity.Administration;

/// <summary>Records sign-ins to existing accounts, for the activity log and the "Last sign-in" date.</summary>
public sealed class SignInHistory(
    ApplicationDbContext db, ActivityLog log, IOpenIddictApplicationManager applications)
{
    /// <param name="wasLockedOut">
    /// Whether the account was already locked before this attempt. Those attempts aren't recorded,
    /// so nobody can flood the log by guessing passwords.
    /// </param>
    /// <param name="returnUrl">Where the user goes next, or null if it isn't a local URL.</param>
    public async Task RecordAsync(ApplicationUser user, bool wasLockedOut, SignInResult result, string? returnUrl)
    {
        if (wasLockedOut || result.RequiresTwoFactor || result.IsNotAllowed)
        {
            return;
        }

        var appName = await GetClientNameAsync(returnUrl)
            ?? (returnUrl?.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase) is true ? "Admin" : "Lunair account");
        log.RecordSignIn(user, result.Succeeded ? ActivityAction.SignedIn : ActivityAction.SignInFailed, appName);

        if (result.IsLockedOut)
        {
            log.RecordAutomaticLock(user);
        }

        await db.SaveChangesAsync();

        if (result.Succeeded)
        {
            // A direct update, so that two sign-ins at the same moment can't conflict.
            await db.Users.Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(u => u.LastSignInAt, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>Finds the app the user is signing in to, when an app sent them here.</summary>
    public async Task<string?> GetClientNameAsync(string? returnUrl)
    {
        if (returnUrl?.IndexOf('?') is not (> 0 and var queryStart))
        {
            return null;
        }

        var clientId = QueryHelpers.ParseQuery(returnUrl[queryStart..])[OpenIddictConstants.Parameters.ClientId].ToString();
        if (string.IsNullOrEmpty(clientId) || await applications.FindByClientIdAsync(clientId) is not { } application)
        {
            return null;
        }

        return await applications.GetLocalizedDisplayNameAsync(application);
    }
}
