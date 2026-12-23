using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages.Roles;

/// <summary>What the rename and delete pages share.</summary>
public abstract class RolePageModel(ApplicationDbContext db) : AdminPageModel
{
    public IdentityRole Role { get; private set; } = null!;
    public int UserCount { get; private set; }

    /// <returns>False if the role doesn't exist or can't be changed.</returns>
    protected async Task<bool> LoadAsync(string id)
    {
        if (await db.Roles.FindAsync(id) is not { } role || RoleAdministration.IsBuiltIn(role))
        {
            return false;
        }

        Role = role;
        UserCount = await db.UserRoles.CountAsync(userRole => userRole.RoleId == id);
        return true;
    }
}
