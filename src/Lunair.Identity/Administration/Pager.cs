namespace Lunair.Identity.Administration;

/// <summary>One page of a list, and the links to the others.</summary>
/// <param name="Filters">The search and filters to keep in the links.</param>
public sealed record Pager(int Page, int Total, string Noun, IReadOnlyDictionary<string, string?> Filters)
{
    public const int PageSize = 10;

    public int Last => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public int Skip => (Page - 1) * PageSize;
    public string Summary => $"{Skip + 1} to {Math.Min(Skip + PageSize, Total)} of {Total.ToCount(Noun)}. Times are in UTC.";

    /// <summary>The first and last pages and those around the current one. Null marks a gap.</summary>
    public IEnumerable<int?> Links
    {
        get
        {
            var previous = 0;
            foreach (var page in Enumerable.Range(1, Last).Where(p => p == 1 || p == Last || Math.Abs(p - Page) <= 2))
            {
                if (page - previous > 1)
                {
                    yield return null;
                }

                yield return page;
                previous = page;
            }
        }
    }

    public static Pager Create(int page, int total, string noun, Dictionary<string, string?> filters)
    {
        var pager = new Pager(1, total, noun, filters.Where(f => !string.IsNullOrEmpty(f.Value)).ToDictionary());
        return pager with { Page = Math.Clamp(page, 1, pager.Last) };
    }

    public Dictionary<string, string> LinkTo(int page)
    {
        var values = Filters.ToDictionary(filter => filter.Key, filter => filter.Value!);
        values["p"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return values;
    }
}
