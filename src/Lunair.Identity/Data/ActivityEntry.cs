namespace Lunair.Identity.Data;

/// <summary>
/// A sign-in, or a change made by an administrator. Names are copied and nothing references other
/// tables, so entries stay readable after an account or role is renamed or deleted.
/// </summary>
public class ActivityEntry
{
    public long Id { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Null when it wasn't done by an account, such as an automatic lock.</summary>
    public string? ActorId { get; init; }

    public required string ActorName { get; init; }

    public required ActivityAction Action { get; init; }

    public required ActivityTarget TargetKind { get; init; }

    /// <summary>Null when the target has no page of its own.</summary>
    public string? TargetId { get; init; }

    public required string TargetName { get; init; }

    public string? Details { get; init; }
}

/// <summary>Stored by name: renaming a value breaks existing entries.</summary>
public enum ActivityAction
{
    SignedIn,
    SignInFailed,
    AccountLocked,
    AccountUnlocked,
    TwoFactorReset,
    SignedOutEverywhere,
    RolesChanged,
    RoleCreated,
    RoleRenamed,
    RoleDeleted,
    AppAdded,
    AppChanged,
    AppDeleted,
    ScopeCreated,
    ScopeChanged,
    ScopeDeleted,
    UserCreated
}

/// <summary>Stored by name: renaming a value breaks existing entries.</summary>
public enum ActivityTarget
{
    User,
    Role,
    App,
    Scope
}
