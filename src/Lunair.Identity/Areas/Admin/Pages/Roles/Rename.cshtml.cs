using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Roles;

public class RenameModel(ApplicationDbContext db, RoleAdministration administration) : RolePageModel(db)
{
    [BindProperty]
    public string? Name { get; set; }

    public string? Problem { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        Name = Role.Name;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        var oldName = Role.Name;
        Problem = await administration.RenameAsync(User, Role, Name);
        if (Problem is not null)
        {
            return Page();
        }

        ShowMessage($"{oldName} is now called {Role.Name}");
        return RedirectToPage("./Index");
    }
}
