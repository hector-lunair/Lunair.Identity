using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

[AllowAnonymous]
public class LoginWith2faModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    [BindProperty]
    public string? Code { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool RememberMe { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Problem { get; private set; }

    public async Task<IActionResult> OnGetAsync() =>
        await signInManager.GetTwoFactorAuthenticationUserAsync() is null
            ? RedirectToPage("./Login", new { ReturnUrl })
            : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        // The password step expires after a few minutes.
        if (await signInManager.GetTwoFactorAuthenticationUserAsync() is null)
        {
            return RedirectToPage("./Login", new { ReturnUrl });
        }

        var code = Code?.Replace(" ", "").Replace("-", "") ?? "";
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            Problem = "Enter all 6 digits.";
            return Page();
        }

        var result = await signInManager.TwoFactorAuthenticatorSignInAsync(code, RememberMe, rememberClient: false);

        if (result.Succeeded)
        {
            return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "~/");
        }

        if (result.IsLockedOut)
        {
            return RedirectToPage("./Lockout");
        }

        Problem = "That code isn’t right. Try the newest one in your app.";
        return Page();
    }
}
