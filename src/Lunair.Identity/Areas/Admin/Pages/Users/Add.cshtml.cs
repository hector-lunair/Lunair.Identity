using Lunair.Identity.Administration;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Users;

public class AddModel(UserAdministration administration) : AdminPageModel
{
    [BindProperty]
    public UserForm Form { get; set; } = new();

    public IReadOnlyList<FieldProblem> Problems { get; private set; } = [];

    /// <summary>Why users can't be added, or null if they can.</summary>
    public string? DefaultPasswordProblem { get; private set; }

    public async Task OnGetAsync() => DefaultPasswordProblem = await administration.FindDefaultPasswordProblemAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        DefaultPasswordProblem = await administration.FindDefaultPasswordProblemAsync();
        if (DefaultPasswordProblem is not null)
        {
            return Page();
        }

        (var user, Problems) = await administration.CreateAsync(User, Form);
        if (user is null)
        {
            return Page();
        }

        ShowMessage("User added", user.EmailConfirmed
            ? $"{user.Email} can sign in now with the default password."
            : $"Send {user.Email} the confirmation link below. Then they can sign in with the default password.");
        return RedirectToPage("./Details", new { id = user.Id });
    }
}
