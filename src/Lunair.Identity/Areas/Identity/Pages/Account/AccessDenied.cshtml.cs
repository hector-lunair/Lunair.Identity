using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lunair.Identity.Areas.Identity.Pages.Account;

/// <summary>Only the Admin area sends people here.</summary>
[AllowAnonymous]
public class AccessDeniedModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    public bool IsAdministrator { get; private set; }
    public bool HasTwoFactor { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        // The session ended while the page was open, for example by signing out everywhere.
        if (await signInManager.ValidateSecurityStampAsync(User) is not { } user
            || await signInManager.UserManager.IsLockedOutAsync(user))
        {
            await signInManager.SignOutAsync();
            return RedirectToPage("./Login", new { ReturnUrl = "/Admin" });
        }

        IsAdministrator = await signInManager.UserManager.IsInRoleAsync(user, AdminArea.Role);
        HasTwoFactor = user.TwoFactorEnabled;
        return Page();
    }
}
