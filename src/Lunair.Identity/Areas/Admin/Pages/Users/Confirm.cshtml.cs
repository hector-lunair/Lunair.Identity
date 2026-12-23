using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Users;

/// <summary>Asks before a change that affects someone's access.</summary>
public class ConfirmModel(UserManager<ApplicationUser> users, UserAdministration administration) : AdminPageModel
{
    public enum Kind
    {
        Lock,
        ResetTwoFactor,
        SignOutEverywhere
    }

    [BindProperty(SupportsGet = true)]
    public string Id { get; set; } = null!;

    [BindProperty(SupportsGet = true)]
    public Kind Change { get; set; }

    public string? Email { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid || await users.FindByIdAsync(Id) is not { } user)
        {
            return NotFound();
        }

        Email = user.Email;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid || await users.FindByIdAsync(Id) is not { } user)
        {
            return NotFound();
        }

        switch (Change)
        {
            case Kind.Lock when await administration.LockAsync(User, user):
                ShowMessage("Account locked", $"{user.Email} can’t sign in until someone unlocks the account.");
                break;
            case Kind.Lock:
                ShowMessage("You can’t lock the last administrator",
                    "Give someone else the Administrator role first, then try again. The account was not locked.", isProblem: true);
                break;
            case Kind.ResetTwoFactor:
                await administration.ResetTwoFactorAsync(User, user);
                ShowMessage("Two-factor reset", $"{user.Email} can sign in with only a password until they set it up again.");
                break;
            default:
                await administration.SignOutEverywhereAsync(User, user);
                ShowMessage("Signed out everywhere", $"{user.Email} has to sign in again in every app.");
                break;
        }

        return RedirectToPage("./Details", new { Id });
    }
}
