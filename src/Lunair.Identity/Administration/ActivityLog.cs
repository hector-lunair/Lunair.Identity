using System.Security.Claims;
using Lunair.Identity.Data;

namespace Lunair.Identity.Administration;

/// <summary>Records what administrators change.</summary>
public sealed class ActivityLog(ApplicationDbContext db)
{
    public const string CommandLine = "Command line";

    /// <summary>
    /// Adds an entry without saving it. Save it in the same transaction as the change it describes,
    /// so that neither can exist without the other.
    /// </summary>
    /// <param name="administrator">Null for changes made from the command line.</param>
    public void Record(ClaimsPrincipal? administrator, ActivityAction action, ApplicationUser target, string? details = null) =>
        db.ActivityEntries.Add(new ActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActorId = administrator?.FindFirstValue(ClaimTypes.NameIdentifier),
            ActorName = administrator is null ? CommandLine : administrator.Identity?.Name ?? "Unknown",
            Action = action,
            TargetId = target.Id,
            TargetName = target.Email ?? target.Id,
            Details = details
        });
}
