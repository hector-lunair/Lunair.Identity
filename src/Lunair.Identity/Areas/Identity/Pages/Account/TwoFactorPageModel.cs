using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

/// <summary>What the authenticator and recovery code pages share. Both come after the password step.</summary>
[AllowAnonymous]
public abstract class TwoFactorPageModel(
    SignInManager<ApplicationUser> signInManager, SignInHistory history) : PageModel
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
        await signInManager.GetTwoFactorAuthenticationUserAsync() is null ? BackToLogin() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        // The password step expires after a few minutes.
        if (await signInManager.GetTwoFactorAuthenticationUserAsync() is not { } user)
        {
            return BackToLogin();
        }

        var wasLockedOut = await signInManager.UserManager.IsLockedOutAsync(user);
        var result = await SignInWithCodeAsync();
        if (result is null)
        {
            return Page();
        }

        var localReturnUrl = Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : null;
        await history.RecordAsync(user, wasLockedOut, result, localReturnUrl);

        if (result.Succeeded)
        {
            return LocalRedirect(localReturnUrl ?? "~/");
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

    private RedirectToPageResult BackToLogin() => RedirectToPage("./Login", new { ReturnUrl });
}
