using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using HipHipParquet.Controls;
using HipHipParquet.Services;

namespace HipHipParquet.Views;

/// <summary>
/// Selection tools: live stats for the selected cells in the status bar, the Copy As… menu
/// (Ctrl+Shift+C) and the hidden-value markers toggle. All view-level; none of it changes data.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Each selected cell costs a column-name lookup, a value read and a string for the distinct
    /// count, all on the UI thread. Past this many cells the status bar shows the count only, which
    /// keeps the worst case to roughly a tenth of a second.
    /// </summary>
    internal const int MaxStatsCells = 100_000;

    /// <summary>How long the selection has to stay still before the stats are computed.</summary>
    private static readonly TimeSpan SelectionStatsDelay = TimeSpan.FromMilliseconds(150);

    private DispatcherTimer? _selectionStatsTimer;

    private void InitializeAnalystTools()
    {
        DataGrid.SelectedCellsChanged += (_, _) => QueueSelectionStatsUpdate();
    }

    /// <summary>
    /// The selected cells, leaving out hidden columns: Ctrl+A selects every column's cells, and a
    /// copy, an edit or the stats shouldn't reach into columns the user has hidden.
    /// </summary>
    private List<DataGridCellInfo> GetSelectedCellsInVisibleColumns()
    {
        var cells = _savedSelectedCells ?? DataGrid.SelectedCells.ToList();
        if (_hiddenColumns.Count == 0)
            return cells;
        return cells.Where(cell => cell.Column?.Visibility == Visibility.Visible).ToList();
    }

    // ── Selection stats ───────────────────────────────────────────────────

    /// <summary>
    /// Shift+arrows and drag-selecting raise one change per step. Restarting a short timer on each
    /// one computes the stats once, when the selection settles, instead of once per step.
    /// </summary>
    private void QueueSelectionStatsUpdate()
    {
        if (_selectionStatsTimer == null)
        {
            _selectionStatsTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = SelectionStatsDelay
            };
            _selectionStatsTimer.Tick += (_, _) =>
            {
                _selectionStatsTimer.Stop();
                UpdateSelectionStats();
            };
        }

        _selectionStatsTimer.Stop();
        _selectionStatsTimer.Start();
    }

    private void UpdateSelectionStats()
    {
        var selected = DataGrid.SelectedCells;
        if (_isTransposed || _originalData == null || selected.Count < 2)
        {
            // One cell's "stats" are just its value; Excel also waits for two.
            SelectionStatsText.Visibility = Visibility.Collapsed;
            SelectionStatsText.Text = string.Empty;
            return;
        }

        if (selected.Count > MaxStatsCells)
        {
            SelectionStatsText.Text = $"{selected.Count:N0} cells selected (too many to summarize)";
            SelectionStatsText.ToolTip = null;
            SelectionStatsText.Visibility = Visibility.Visible;
            return;
        }

        var values = GetSelectedCellsInVisibleColumns()
            .Where(cell => GetBoundColumnName(cell.Column) is { } name && name is not (RowNumberColumnName or SourceFileColumnName))
            .Select(CopyHelper.GetCellRawValue);
        var stats = SelectionStats.Compute(values);
        if (stats.Count == 0)
        {
            SelectionStatsText.Visibility = Visibility.Collapsed;
            return;
        }

        SelectionStatsText.Text = stats.ToStatusText();
        SelectionStatsText.ToolTip = stats.NumericCount > 0 && stats.NumericCount < stats.Count - stats.Nulls
            ? $"Sum, average, min and max cover the {stats.NumericCount:N0} numeric cells. Distinct leaves out NULL."
            : "Distinct leaves out NULL. Blank counts empty and whitespace-only text, which isn't NULL.";
        SelectionStatsText.Visibility = Visibility.Visible;
    }

    // ── Copy As… ──────────────────────────────────────────────────────────

    private void OnCopyAsMenuClick(object sender, RoutedEventArgs e) => ShowCopyAsMenu();

    /// <summary>
    /// A small menu of clipboard formats at the current cell. Tab-separated with headers comes
    /// first, so Ctrl+Shift+C then Enter still does what Ctrl+Shift+C alone used to.
    /// </summary>
    private void ShowCopyAsMenu()
    {
        if (GetSelectedCellsInVisibleColumns().Count == 0)
        {
            StatusText.Text = "Select some cells to copy";
            return;
        }

        var menu = new ContextMenu();
        void Add(string header, string tip, Action action)
        {
            var item = new MenuItem { Header = header, ToolTip = tip };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("_Tab-separated with headers", "Pastes into Excel and Sheets as cells", () => CopySelectionToClipboard("\t", true));
        Add("_CSV with headers", "Comma-separated, quoted where needed", () => CopySelectionToClipboard(",", true));
        Add("_Markdown table", "For Jira, GitHub, Slack and docs", CopySelectionAsMarkdown);
        Add("_SQL IN list", "The distinct values as IN ('a', 'b', 'c'), for a WHERE clause", CopySelectionAsSqlInList);

        var currentCell = DataGrid.CurrentCell;
        var anchor = currentCell.IsValid ? FindCellElement(currentCell) : null;
        menu.PlacementTarget = anchor ?? (UIElement)DataGrid;
        menu.Placement = anchor != null ? PlacementMode.Bottom : PlacementMode.Center;
        menu.Opened += (_, _) =>
        {
            if (menu.Items.Count > 0 && menu.Items[0] is MenuItem first)
                first.Focus();
        };
        menu.IsOpen = true;
    }

    /// <summary>The realised cell element for <paramref name="cellInfo"/>, or null when it is scrolled out of view.</summary>
    private DataGridCell? FindCellElement(DataGridCellInfo cellInfo)
    {
        if (cellInfo.Column == null || DataGrid.ItemContainerGenerator.ContainerFromItem(cellInfo.Item) is not DataGridRow row)
            return null;
        return cellInfo.Column.GetCellContent(row)?.Parent as DataGridCell;
    }

    private void CopySelectionAsMarkdown() => OnCopyAsMarkdownClick(this, new RoutedEventArgs());

    private void OnCopyAsSqlInListClick(object sender, RoutedEventArgs e) => CopySelectionAsSqlInList();

    private void CopySelectionAsSqlInList()
    {
        try
        {
            var cells = GetSelectedCellsInVisibleColumns()
                .Where(cell => GetBoundColumnName(cell.Column) is not (RowNumberColumnName or SourceFileColumnName))
                .ToList();
            if (cells.Count == 0)
            {
                StatusText.Text = "No cells selected to copy";
                return;
            }

            var text = CopyHelper.FormatCellsAsSqlInList(DataGrid, cells, out var nullCount, out var valueCount);
            if (text.Length == 0)
            {
                StatusText.Text = "The selected cells are all NULL; there's nothing to list";
                return;
            }

            Clipboard.SetText(text);
            var copied = $"Copied a SQL IN list of {valueCount:N0} distinct value{(valueCount == 1 ? string.Empty : "s")}";
            StatusText.Text = nullCount > 0
                ? $"{copied}; NULL was left out (IN never matches NULL, so add OR col IS NULL)"
                : copied;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Error copying to clipboard: {UserFacingError.Describe(ex)}", "Copy Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = "Copy failed";
        }
    }

    // ── Hidden-value markers ──────────────────────────────────────────────

    private void OnShowValueMarkersClick(object sender, RoutedEventArgs e)
    {
        CellValueText.ShowMarkers = ShowValueMarkersMenuItem.IsChecked;
        foreach (var cellText in FindVisualChildren<CellValueText>(DataGrid))
            cellText.Render();

        StatusText.Text = CellValueText.ShowMarkers
            ? "Marking NULL, empty and whitespace-only cells, padding and lost leading zeros"
            : "Hidden-value markers off: cells show plain text";
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }
}
