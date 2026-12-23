using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Lunair.Identity.Areas.Admin.Pages;

public class ActivityModel(ApplicationDbContext db) : PageModel
{
    private const int PageSize = 50;

    public IReadOnlyList<ActivityEntry> Entries { get; private set; } = [];

    /// <summary>Where the next page starts, or null on the last one.</summary>
    public long? OlderThan { get; private set; }

    public async Task OnGetAsync(long? before, CancellationToken cancellationToken)
    {
        // Reads one extra entry to know whether there are older ones.
        var entries = await db.ActivityEntries.AsNoTracking()
            .Where(entry => before == null || entry.Id < before)
            .OrderByDescending(entry => entry.Id)
            .Take(PageSize + 1)
            .ToListAsync(cancellationToken);

        Entries = [.. entries.Take(PageSize)];
        OlderThan = entries.Count > PageSize ? Entries[^1].Id : null;
    }
}
