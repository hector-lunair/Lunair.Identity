namespace Lunair.Identity.Administration;

/// <summary>Something to fix in a form.</summary>
/// <param name="Field">The id of the field.</param>
/// <param name="Summary">What to do, for the list at the top of the page.</param>
/// <param name="Text">What is wrong, shown next to the field.</param>
public sealed record FieldProblem(string Field, string Summary, string Text);

/// <summary>A text field with its label, hint and problem. See Shared/_Field.cshtml.</summary>
/// <param name="Rows">More than one for a multi-line field.</param>
public sealed record TextField(
    string Id, string Label, string Hint, string? Value, IReadOnlyList<FieldProblem> Problems,
    int Rows = 1, int? MaxLength = null, bool IsReadOnly = false)
{
    public string? Problem => Problems.FirstOrDefault(problem => problem.Field == Id)?.Text;
    public string DescribedBy => Problem is null ? $"{Id}-hint" : $"{Id}-hint {Id}-problem";
}

public static class Forms
{
    /// <summary>Reads a field that takes one value per line.</summary>
    public static List<string> ToLines(this string? text) =>
        [.. (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()];

    /// <summary>Describes a changed list for the activity log, or returns null if nothing changed.</summary>
    public static string? DescribeChange(string label, IEnumerable<string> before, IEnumerable<string> after)
    {
        var (old, current) = (before.ToList(), after.ToList());
        var changes = new[] { ("added", Values: current.Except(old)), ("removed", Values: old.Except(current)) }
            .Where(change => change.Values.Any())
            .Select(change => $"{change.Item1} {string.Join(", ", change.Values)}")
            .ToList();
        return changes.Count == 0 ? null : $"{label}: {string.Join("; ", changes)}.";
    }
}
