using Lunair.Identity.Administration;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Scopes;

public class DeleteModel(ScopeAdministration administration, ClientAppAdministration apps) : AdminPageModel
{
    public ApiScope Scope { get; private set; } = null!;

    /// <summary>The names of the apps that can ask for it.</summary>
    public IReadOnlyList<string> Apps { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string id)
    {
        if (await administration.FindAsync(id) is not { } scope)
        {
            return NotFound();
        }

        Scope = scope;
        Apps = [.. (await apps.ListAsync()).Where(app => app.Allows(scope.Value)).Select(app => app.Name)];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (await administration.FindAsync(id) is not { } scope)
        {
            return NotFound();
        }

        await administration.DeleteAsync(User, scope);
        ShowMessage($"{scope.Name} was deleted");
        return RedirectToPage("./Index");
    }
}
