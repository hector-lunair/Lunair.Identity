using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

/// <summary>What the authenticator and recovery code pages share. Both come after the password step.</summary>
[AllowAnonymous]
public abstract class TwoFactorPageModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    [BindProperty]
    public string? Code { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool RememberMe { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Problem { get; protected set; }

    protected SignInManager<ApplicationUser> SignInManager => signInManager;

    protected abstract string WrongCodeMessage { get; }

    public async Task<IActionResult> OnGetAsync() =>
        await HasPassedPasswordStepAsync() ? Page() : BackToLogin();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await HasPassedPasswordStepAsync())
        {
            return BackToLogin();
        }

        var result = await SignInWithCodeAsync();
        if (result is null)
        {
            return Page();
        }

        if (result.Succeeded)
        {
            return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "~/");
        }

        if (result.IsLockedOut)
        {
            return RedirectToPage("./Lockout");
        }

        Problem = WrongCodeMessage;
        return Page();
    }

    /// <summary>Returns null, and sets <see cref="Problem"/>, if the code isn't worth checking.</summary>
    protected abstract Task<SignInResult?> SignInWithCodeAsync();

    // The password step expires after a few minutes.
    private async Task<bool> HasPassedPasswordStepAsync() =>
        await signInManager.GetTwoFactorAuthenticationUserAsync() is not null;

    private RedirectToPageResult BackToLogin() => RedirectToPage("./Login", new { ReturnUrl });
}
