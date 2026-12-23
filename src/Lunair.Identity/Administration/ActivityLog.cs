using System.Security.Claims;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Identity;

namespace Lunair.Identity.Administration;

/// <summary>
/// Adds entries to the activity log without saving them. Save them in the same transaction as the
/// change they describe, so that neither can exist without the other.
/// </summary>
public sealed class ActivityLog(ApplicationDbContext db)
{
    public const string CommandLine = "Command line";
    public const string System = "System";

    /// <param name="administrator">Null for changes made from the command line.</param>
    public void Record(ClaimsPrincipal? administrator, ActivityAction action, ApplicationUser user, string? details = null) =>
        Record(administrator, action, ActivityTarget.User, user.Id, user.Email ?? user.Id, details);

    public void Record(ClaimsPrincipal administrator, ActivityAction action, IdentityRole role, string? details = null) =>
        Record(administrator, action, ActivityTarget.Role, role.Id, role.Name!, details);

    public void RecordSignIn(ApplicationUser user, ActivityAction action, string appName) =>
        Add(user.Id, user.Email ?? user.Id, action, ActivityTarget.App, null, appName);

    public void RecordAutomaticLock(ApplicationUser user) =>
        Add(null, System, ActivityAction.AccountLocked, ActivityTarget.User, user.Id, user.Email ?? user.Id, "Too many failed sign-ins");

    public void Record(ClaimsPrincipal? administrator, ActivityAction action,
        ActivityTarget targetKind, string targetId, string targetName, string? details) =>
        Add(administrator?.FindFirstValue(ClaimTypes.NameIdentifier),
            administrator is null ? CommandLine : administrator.Identity?.Name ?? "Unknown",
            action, targetKind, targetId, targetName, details);

    private void Add(string? actorId, string actorName, ActivityAction action,
        ActivityTarget targetKind, string? targetId, string targetName, string? details = null) =>
        db.ActivityEntries.Add(new ActivityEntry
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActorId = actorId,
            ActorName = actorName,
            Action = action,
            TargetKind = targetKind,
            TargetId = targetId,
            TargetName = targetName,
            Details = details
        });
}
