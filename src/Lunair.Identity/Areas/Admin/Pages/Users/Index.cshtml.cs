using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages.Users;

public class IndexModel(ApplicationDbContext db) : PageModel
{
    public sealed record Row(ApplicationUser User, List<string> Roles);

    /// <summary>Part of the email address.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    [BindProperty(SupportsGet = true)]
    public UserStatus? Status { get; set; }

    /// <summary>A role ID, or "none" for users without roles.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Role { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool? TwoFactor { get; set; }

    [BindProperty(SupportsGet = true)]
    public int P { get; set; } = 1;

    public IReadOnlyList<(string Id, string Name)> Roles { get; private set; } = [];
    public IReadOnlyList<Row> Users { get; private set; } = [];
    public Pager Pager { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Q = Q?.Trim();
        Roles = [.. (await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(cancellationToken)).Select(r => (r.Id, r.Name!))];

        var users = Filter(db.Users.AsNoTracking());
        Pager = Pager.Create(P, await users.CountAsync(cancellationToken), "user", new()
        {
            ["q"] = Q, ["status"] = Status?.ToString(), ["role"] = Role, ["twoFactor"] = TwoFactor?.ToString()
        });
        Users = await users.OrderBy(u => u.NormalizedEmail).ThenBy(u => u.Id).Skip(Pager.Skip).Take(Pager.PageSize)
            .Select(u => new Row(u, (from userRole in db.UserRoles
                                     join role in db.Roles on userRole.RoleId equals role.Id
                                     where userRole.UserId == u.Id
                                     orderby role.Name
                                     select role.Name).ToList()))
            .ToListAsync(cancellationToken);
    }

    private IQueryable<ApplicationUser> Filter(IQueryable<ApplicationUser> users)
    {
        if (!string.IsNullOrEmpty(Q))
        {
            var email = Q.ToUpperInvariant();
            users = users.Where(u => u.NormalizedEmail!.Contains(email));
        }

        // Matches Display.GetStatus.
        var now = DateTimeOffset.UtcNow;
        users = Status switch
        {
            UserStatus.Locked => users.Where(u => u.LockoutEnd > now),
            UserStatus.Active => users.Where(u => u.EmailConfirmed && (u.LockoutEnd == null || u.LockoutEnd <= now)),
            UserStatus.Unconfirmed => users.Where(u => !u.EmailConfirmed && (u.LockoutEnd == null || u.LockoutEnd <= now)),
            _ => users
        };

        users = Role switch
        {
            null or "" => users,
            "none" => users.Where(u => !db.UserRoles.Any(r => r.UserId == u.Id)),
            _ => users.Where(u => db.UserRoles.Any(r => r.UserId == u.Id && r.RoleId == Role))
        };

        return TwoFactor is { } twoFactor ? users.Where(u => u.TwoFactorEnabled == twoFactor) : users;
    }
}
