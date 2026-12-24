using System.Globalization;
using Lunair.Identity.Data;

namespace Lunair.Identity.Administration;

public enum UserStatus
{
    Active,
    Locked,
    Unconfirmed
}

/// <summary>How the Admin pages write things.</summary>
public static class Display
{
    public static UserStatus GetStatus(this ApplicationUser user) =>
        user.LockoutEnd > DateTimeOffset.UtcNow ? UserStatus.Locked
        : user.EmailConfirmed ? UserStatus.Active
        : UserStatus.Unconfirmed;

    /// <summary>In UTC, such as "Today, 05:12" or "19 Dec, 14:22". The year only shows when it isn't this one.</summary>
    public static string ToDisplayTime(this DateTimeOffset time, DateTimeOffset now)
    {
        time = time.ToUniversalTime();
        now = now.ToUniversalTime();
        var day = (now.Date - time.Date).Days switch
        {
            0 => "Today",
            1 => "Yesterday",
            _ => time.ToString(time.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture)
        };
        return $"{day}, {time.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    public static string ToCount(this int count, string singular) => count == 1 ? $"1 {singular}" : $"{count} {singular}s";

    public static string ToLabel(this ActivityAction action) => action switch
    {
        ActivityAction.SignedIn => "Signed in",
        ActivityAction.SignInFailed => "Sign-in failed",
        ActivityAction.AccountLocked => "Locked account",
        ActivityAction.AccountUnlocked => "Unlocked account",
        ActivityAction.TwoFactorReset => "Reset two-factor",
        ActivityAction.SignedOutEverywhere => "Signed out everywhere",
        ActivityAction.RolesChanged => "Changed roles",
        ActivityAction.RoleCreated => "Created role",
        ActivityAction.RoleRenamed => "Renamed role",
        ActivityAction.RoleDeleted => "Deleted role",
        ActivityAction.AppAdded => "Added client app",
        ActivityAction.AppChanged => "Changed client app",
        ActivityAction.AppDeleted => "Deleted client app",
        ActivityAction.ScopeCreated => "Added scope",
        ActivityAction.ScopeChanged => "Changed scope",
        ActivityAction.ScopeDeleted => "Deleted scope",
        ActivityAction.UserCreated => "Added user",
        _ => action.ToString()
    };
}
