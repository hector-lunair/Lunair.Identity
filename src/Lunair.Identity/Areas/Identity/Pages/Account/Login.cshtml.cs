using System.ComponentModel.DataAnnotations;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

/// <summary>Asks for the email, then the password. Both steps are one page, so the email stays out of the URL.</summary>
[AllowAnonymous]
public class LoginModel(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    SignInHistory history) : PageModel
{
    [BindProperty]
    public string? Email { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public bool RememberMe { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool AskForPassword { get; private set; }
    public bool NeedsConfirmation { get; private set; }
    public string? ClientName { get; private set; }
    public string? Problem { get; private set; }

    public async Task OnGetAsync()
    {
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        ClientName = await GetClientNameAsync();
    }

    // Always continues to the password, so this step doesn't reveal which emails have an account.
    public async Task<IActionResult> OnPostAsync()
    {
        if (!HasValidEmail())
        {
            Problem = "Enter an email address, like name@example.com.";
            ClientName = await GetClientNameAsync();
            return Page();
        }

        AskForPassword = true;
        return Page();
    }

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        if (!HasValidEmail())
        {
            return RedirectToPage("./Login", new { ReturnUrl });
        }

        AskForPassword = true;

        if (string.IsNullOrEmpty(Password))
        {
            Problem = "Enter your password.";
            return Page();
        }

        var user = await userManager.FindByNameAsync(Email!);
        var wasLockedOut = user is not null && await userManager.IsLockedOutAsync(user);
        var result = await signInManager.PasswordSignInAsync(Email!, Password, RememberMe, lockoutOnFailure: true);
        if (user is not null)
        {
            await history.RecordAsync(user, wasLockedOut, result, GetLocalReturnUrl());
        }

        if (result.Succeeded)
        {
            return LocalRedirect(GetLocalReturnUrl() ?? "~/");
        }

        if (result.RequiresTwoFactor)
        {
            return RedirectToPage("./LoginWith2fa", new { ReturnUrl, RememberMe });
        }

        if (result.IsLockedOut)
        {
            return RedirectToPage("./Lockout");
        }

        if (result.IsNotAllowed)
        {
            return await HandleUnconfirmedAccountAsync(user);
        }

        Problem = "That email and password don’t match. Try again.";
        return Page();
    }

    // Identity stops at an unconfirmed account before it checks the password. Check it here, and count
    // failures, so that only the account's owner learns that the account exists.
    private async Task<IActionResult> HandleUnconfirmedAccountAsync(ApplicationUser? user)
    {
        if (user is not null)
        {
            if (await userManager.IsLockedOutAsync(user))
            {
                return RedirectToPage("./Lockout");
            }

            if (await userManager.CheckPasswordAsync(user, Password!))
            {
                NeedsConfirmation = true;
                Problem = "Confirm your email address before you sign in.";
                return Page();
            }

            await userManager.AccessFailedAsync(user);
            var isLockedOut = await userManager.IsLockedOutAsync(user);
            await history.RecordAsync(user, wasLockedOut: false,
                isLockedOut ? SignInResult.LockedOut : SignInResult.Failed, GetLocalReturnUrl());
            if (isLockedOut)
            {
                return RedirectToPage("./Lockout");
            }
        }

        Problem = "That email and password don’t match. Try again.";
        return Page();
    }

    private bool HasValidEmail()
    {
        Email = Email?.Trim();
        return !string.IsNullOrEmpty(Email) && new EmailAddressAttribute().IsValid(Email);
    }

    private string? GetLocalReturnUrl() => Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : null;

    private Task<string?> GetClientNameAsync() => history.GetClientNameAsync(GetLocalReturnUrl());
}
