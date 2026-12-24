using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages;

public class ActivityModel(ApplicationDbContext db) : PageModel
{
    public enum Kind
    {
        SignIns,
        FailedSignIns,
        AccountChanges,
        RoleChanges,
        AppChanges
    }

    private static readonly Dictionary<Kind, ActivityAction[]> Actions = new()
    {
        [Kind.SignIns] = [ActivityAction.SignedIn],
        [Kind.FailedSignIns] = [ActivityAction.SignInFailed],
        [Kind.AccountChanges] =
        [
            ActivityAction.UserCreated, ActivityAction.AccountLocked, ActivityAction.AccountUnlocked,
            ActivityAction.TwoFactorReset, ActivityAction.SignedOutEverywhere
        ],
        [Kind.RoleChanges] =
        [
            ActivityAction.RolesChanged, ActivityAction.RoleCreated,
            ActivityAction.RoleRenamed, ActivityAction.RoleDeleted
        ],
        [Kind.AppChanges] =
        [
            ActivityAction.AppAdded, ActivityAction.AppChanged, ActivityAction.AppDeleted,
            ActivityAction.ScopeCreated, ActivityAction.ScopeChanged, ActivityAction.ScopeDeleted
        ]
    };

    /// <summary>Part of who did it, or of the affected item.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Who { get; set; }

    [BindProperty(SupportsGet = true)]
    public Kind? What { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? From { get; set; }

    /// <summary>The last day to include.</summary>
    [BindProperty(SupportsGet = true)]
    public DateOnly? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public int P { get; set; } = 1;

    public bool HasFilters => !string.IsNullOrWhiteSpace(Who) || What is not null || From is not null || To is not null;
    public IReadOnlyList<ActivityEntry> Entries { get; private set; } = [];
    public Pager Pager { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var entries = db.ActivityEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(Who))
        {
            // Escapes the wildcards, so an underscore in an email only matches an underscore.
            var who = $"%{Who.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_")}%";
            entries = entries.Where(e =>
                EF.Functions.ILike(e.ActorName, who, @"\") || EF.Functions.ILike(e.TargetName, who, @"\"));
        }

        if (What is { } what)
        {
            var actions = Actions[what];
            entries = entries.Where(e => actions.Contains(e.Action));
        }

        if (From is { } from)
        {
            var start = new DateTimeOffset(from, TimeOnly.MinValue, TimeSpan.Zero);
            entries = entries.Where(e => e.OccurredAt >= start);
        }

        if (To is { } to && to < DateOnly.MaxValue)
        {
            var end = new DateTimeOffset(to.AddDays(1), TimeOnly.MinValue, TimeSpan.Zero);
            entries = entries.Where(e => e.OccurredAt < end);
        }

        Pager = Pager.Create(P, await entries.CountAsync(cancellationToken), "event", new()
        {
            ["who"] = Who, ["what"] = What?.ToString(), ["from"] = From?.ToString("O"), ["to"] = To?.ToString("O")
        });
        Entries = await entries.OrderByDescending(e => e.Id).Skip(Pager.Skip).Take(Pager.PageSize).ToListAsync(cancellationToken);
    }
}
