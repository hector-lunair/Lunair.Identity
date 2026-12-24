using System.Text;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages.Users;

public class DetailsModel(
    ApplicationDbContext db, UserManager<ApplicationUser> users, UserAdministration administration) : AdminPageModel
{
    public ApplicationUser Account { get; private set; } = null!;
    public IReadOnlyList<(string Name, bool Assigned)> Roles { get; private set; } = [];
    public IReadOnlyList<ActivityEntry> Activity { get; private set; } = [];

    /// <summary>Null if the email is already confirmed.</summary>
    public string? ConfirmationLink { get; private set; }

    /// <summary>When an automatic lock ends, or null if an administrator must unlock the account.</summary>
    public DateTimeOffset? UnlocksAt => Account.LockoutEnd == DateTimeOffset.MaxValue ? null : Account.LockoutEnd;

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        if (await users.FindByIdAsync(id) is not { } user)
        {
            return NotFound();
        }

        Account = user;
        var assigned = await users.GetRolesAsync(user);
        Roles = [.. (await db.Roles.Select(role => role.Name!).Order().ToListAsync(cancellationToken))
            .Select(name => (name, assigned.Contains(name)))];
        Activity = await db.ActivityEntries.AsNoTracking()
            .Where(entry => entry.ActorId == id || entry.TargetId == id)
            .OrderByDescending(entry => entry.Id)
            .Take(5)
            .ToListAsync(cancellationToken);
        ConfirmationLink = user.EmailConfirmed ? null : await CreateConfirmationLinkAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostRolesAsync(string id, string[] roles)
    {
        if (await users.FindByIdAsync(id) is not { } user)
        {
            return NotFound();
        }

        if (await administration.SetRolesAsync(User, user, roles))
        {
            ShowMessage("Roles saved", "Apps they’re using now can take up to an hour to notice.");
        }
        else
        {
            ShowMessage("You can’t remove the last administrator",
                "Give someone else the Administrator role first, then try again. No roles were changed.", isProblem: true);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostUnlockAsync(string id)
    {
        if (await users.FindByIdAsync(id) is not { } user)
        {
            return NotFound();
        }

        await administration.UnlockAsync(User, user);
        ShowMessage("Account unlocked", $"{user.Email} can sign in again.");
        return RedirectToPage(new { id });
    }

    // The same link that Identity makes when someone registers.
    private async Task<string?> CreateConfirmationLinkAsync(ApplicationUser user)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        return Url.Page("/Account/ConfirmEmail", pageHandler: null,
            values: new { area = "Identity", userId = user.Id, code }, protocol: Request.Scheme);
    }
}
