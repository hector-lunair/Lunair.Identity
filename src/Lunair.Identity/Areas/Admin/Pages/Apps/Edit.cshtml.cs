using Lunair.Identity.Administration;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Apps;

/// <summary>Changes a client app, or adds one when there is no id.</summary>
public class EditModel(ClientAppAdministration administration, ScopeAdministration scopes) : AdminPageModel
{
    [BindProperty]
    public ClientAppForm Form { get; set; } = new();

    /// <summary>Null when adding one.</summary>
    public ClientApp? App { get; private set; }

    public IReadOnlyList<ScopeOption> ScopeOptions { get; private set; } = [];
    public IReadOnlyList<FieldProblem> Problems { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (App is not null)
        {
            Form = new ClientAppForm
            {
                Name = App.Name,
                RedirectAddresses = string.Join('\n', App.RedirectAddresses),
                PostLogoutAddresses = string.Join('\n', App.PostLogoutAddresses),
                Scopes = [.. ScopeOptions.Select(scope => scope.Value).Where(App.Allows)]
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        Problems = App is null
            ? await administration.CreateAsync(User, Form)
            : await administration.UpdateAsync(User, App, Form);
        if (Problems.Count > 0)
        {
            return Page();
        }

        ShowMessage($"{Form.Name!.Trim()} was {(App is null ? "added" : "saved")}");
        return RedirectToPage("./Index");
    }

    /// <returns>False if the app doesn't exist.</returns>
    private async Task<bool> LoadAsync(string? id)
    {
        ScopeOptions = await scopes.ListOptionsAsync();
        App = id is null ? null : await administration.FindAsync(id);
        return id is null || App is not null;
    }
}
