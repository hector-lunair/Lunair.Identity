using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages.Roles;

public class IndexModel(ApplicationDbContext db, RoleAdministration administration) : AdminPageModel
{
    public sealed record Row(IdentityRole Role, int Users);

    [BindProperty]
    public string? Name { get; set; }

    public string? Problem { get; private set; }
    public IReadOnlyList<Row> Roles { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Roles = await db.Roles.AsNoTracking()
            .OrderBy(role => role.Name)
            .Select(role => new Row(role, db.UserRoles.Count(userRole => userRole.RoleId == role.Id)))
            .ToListAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        Problem = await administration.CreateAsync(User, Name);
        if (Problem is not null)
        {
            await OnGetAsync(cancellationToken);
            return Page();
        }

        ShowMessage($"{Name!.Trim()} was created");
        return RedirectToPage();
    }
}
