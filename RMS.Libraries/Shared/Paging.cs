namespace RMS.Libraries.Shared;

/// <summary>Search, sort and page values read from the query string. Always normalize before use.</summary>
public class ListQuery
{
    public string? Search { get; set; }
    public string? Sort { get; set; }
    public bool Desc { get; set; }
    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    /// <summary>"active" (default), "inactive" or "all".</summary>
    public string Status { get; set; } = "active";

    public int Limit => Math.Clamp(PageSize, 10, 100);
    public int Offset => (Math.Clamp(PageNumber, 1, 100_000) - 1) * Limit;
    public bool? IsActive => Status switch { "all" => null, "inactive" => false, _ => true };

    /// <summary>An ILIKE pattern with the user's wildcards escaped, or null when not searching.</summary>
    public string? Pattern => ToPattern(Search);

    public static string? ToPattern(string? search)
    {
        var term = (search ?? "").Trim();
        if (term.Length == 0) return null;
        if (term.Length > 100) term = term[..100];
        return "%" + term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
    }

    /// <summary>Column names cannot be SQL parameters, so only names from the given map ever reach the query.</summary>
    public string OrderBy(IReadOnlyDictionary<string, string> columns, string defaultKey)
    {
        var column = Sort is not null && columns.TryGetValue(Sort, out var match) ? match : columns[defaultKey];
        return $"{column} {(Desc ? "DESC" : "ASC")} NULLS LAST";
    }
}

public sealed record PageResult<T>(IReadOnlyList<T> Items, long Total, int PageNumber, int PageSize)
{
    public int PageCount => (int)Math.Max(1, (Total + PageSize - 1) / PageSize);
    public long From => Total == 0 ? 0 : (long)(PageNumber - 1) * PageSize + 1;
    public long To => Math.Min(Total, (long)PageNumber * PageSize);

    public static PageResult<T> Create(IReadOnlyList<T> items, long total, ListQuery query) =>
        new(items, total, Math.Clamp(query.PageNumber, 1, 100_000), query.Limit);
}

public sealed class SelectOption
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Detail { get; set; }
    public bool IsActive { get; set; } = true;
}
