namespace Lunair.Identity.Data;

/// <summary>
/// One change made by an administrator. Names are copied and nothing references other tables,
/// so entries stay readable after an account is renamed or deleted.
/// </summary>
public class ActivityEntry
{
    public long Id { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Null for changes made from the command line.</summary>
    public string? ActorId { get; init; }

    public required string ActorName { get; init; }

    public required ActivityAction Action { get; init; }

    public required string TargetId { get; init; }

    public required string TargetName { get; init; }

    public string? Details { get; init; }
}

/// <summary>Stored by name: renaming a value breaks existing entries.</summary>
public enum ActivityAction
{
    RoleAssigned
}
