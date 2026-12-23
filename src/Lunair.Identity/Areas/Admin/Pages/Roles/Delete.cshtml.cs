using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Roles;

public class DeleteModel(ApplicationDbContext db, RoleAdministration administration) : RolePageModel(db)
{
    public async Task<IActionResult> OnGetAsync(string id) => await LoadAsync(id) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        await administration.DeleteAsync(User, Role);
        ShowMessage($"{Role.Name} was deleted");
        return RedirectToPage("./Index");
    }
}
