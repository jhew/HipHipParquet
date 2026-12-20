namespace HipHipParquet.Models;

/// <summary>
/// Represents a saved view or filter configuration that can be restored.
/// </summary>
public class SavedView
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Dictionary<string, HashSet<string>> ColumnFilters { get; set; } = [];
    public string GlobalSearch { get; set; } = string.Empty;
    public string Sort { get; set; } = string.Empty;

    /// <summary>
    /// Columns hidden in the grid. Null in views saved before this existed, which leaves the
    /// current hidden columns alone; an empty list means the view hides nothing.
    /// </summary>
    public List<string>? HiddenColumns { get; set; }

    /// <summary>
    /// Columns pinned on the left, in order. Null in views saved before this existed, which
    /// leaves the current pins alone; an empty list means the view pins nothing.
    /// </summary>
    public List<string>? PinnedColumns { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
