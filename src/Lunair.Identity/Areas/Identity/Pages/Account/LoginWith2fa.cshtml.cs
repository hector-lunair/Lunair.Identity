using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

public class LoginWith2faModel(SignInManager<ApplicationUser> signInManager, SignInHistory history)
    : TwoFactorPageModel(signInManager, history)
{
    protected override string WrongCodeMessage => "That code isn’t right. Try the newest one in your app.";

    protected override async Task<SignInResult?> SignInWithCodeAsync()
    {
        var code = Code?.Replace(" ", "").Replace("-", "") ?? "";
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            Problem = "Enter all 6 digits.";
            return null;
        }

        return await SignInManager.TwoFactorAuthenticatorSignInAsync(code, RememberMe, rememberClient: false);
    }
}
