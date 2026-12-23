using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

/// <summary>
/// A recovery sign-in is never remembered: RememberMe is only kept for the link back to the authenticator page.
/// </summary>
public class LoginWithRecoveryCodeModel(SignInManager<ApplicationUser> signInManager, SignInHistory history)
    : TwoFactorPageModel(signInManager, history)
{
    protected override string WrongCodeMessage => "That recovery code isn’t right, or it was already used.";

    protected override async Task<SignInResult?> SignInWithCodeAsync()
    {
        var code = Code?.Replace(" ", "");
        if (string.IsNullOrEmpty(code))
        {
            Problem = "Enter one of your recovery codes.";
            return null;
        }

        return await SignInManager.TwoFactorRecoveryCodeSignInAsync(code);
    }
}
