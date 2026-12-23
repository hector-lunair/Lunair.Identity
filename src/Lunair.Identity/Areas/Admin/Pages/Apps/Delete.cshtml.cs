using Lunair.Identity.Administration;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Apps;

public class DeleteModel(ClientAppAdministration administration) : AdminPageModel
{
    [BindProperty]
    public string? Confirmation { get; set; }

    public ClientApp App { get; private set; } = null!;
    public string? Problem { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id) => await LoadAsync(id) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (Confirmation?.Trim() != App.ClientId)
        {
            Problem = "That doesn’t match the client ID. Nothing was deleted.";
            return Page();
        }

        await administration.DeleteAsync(User, App);
        ShowMessage($"{App.Name} was deleted");
        return RedirectToPage("./Index");
    }

    private async Task<bool> LoadAsync(string id)
    {
        App = (await administration.FindAsync(id))!;
        return App is not null;
    }
}
