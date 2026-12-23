using Lunair.Identity.Administration;
using Microsoft.AspNetCore.Mvc;

namespace Lunair.Identity.Areas.Admin.Pages.Scopes;

/// <summary>Changes a scope, or adds one when there is no id.</summary>
public class EditModel(ScopeAdministration administration) : AdminPageModel
{
    [BindProperty]
    public ScopeForm Form { get; set; } = new();

    /// <summary>Null when adding one.</summary>
    public ApiScope? Scope { get; private set; }

    public IReadOnlyList<FieldProblem> Problems { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string? id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (Scope is not null)
        {
            Form = new ScopeForm
            {
                Name = Scope.Name,
                Description = Scope.Settings.Description,
                Apis = string.Join('\n', Scope.Apis)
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

        Problems = Scope is null
            ? await administration.CreateAsync(User, Form)
            : await administration.UpdateAsync(User, Scope, Form);
        if (Problems.Count > 0)
        {
            return Page();
        }

        var isNew = Scope is null;
        ShowMessage($"{Form.Name!.Trim()} was {(isNew ? "added" : "saved")}",
            isNew ? "Now allow it in each client app that needs it." : "Apps that people are using now can take up to an hour to notice.");
        return RedirectToPage("./Index");
    }

    /// <returns>False if the scope doesn't exist.</returns>
    private async Task<bool> LoadAsync(string? id)
    {
        Scope = id is null ? null : await administration.FindAsync(id);
        return id is null || Scope is not null;
    }
}
