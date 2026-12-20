using System.ComponentModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using HipHipParquet.Services;

namespace HipHipParquet.Views;

/// <summary>
/// The transposed grid: each column of the data becomes a row and each record a column, which
/// makes wide files with few rows readable. It is a read-only copy of the current view (filters,
/// search and sort applied) shown in place of the main grid, so editing, filtering and the grid's
/// context menu stay on the main grid and none of them needs a transposed variant.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Records become grid columns, and a WPF DataGrid slows badly past a few thousand columns,
    /// so the transposed view shows the first records of the current view only.
    /// </summary>
    internal const int MaxTransposedRecords = 1000;

    /// <summary>
    /// Every value is copied into the transposed table on the UI thread, so the record limit
    /// alone is not enough: 1,000 records of a 2,000-column file is two million strings. The
    /// record count shrinks so records × columns stays within this budget.
    /// </summary>
    internal const int MaxTransposedCells = 200_000;

    /// <summary>
    /// How many records to transpose for a table with <paramref name="dataColumnCount"/> data
    /// columns: at most <see cref="MaxTransposedRecords"/>, fewer for wide tables so the cell
    /// count stays within <see cref="MaxTransposedCells"/>, and always at least one.
    /// </summary>
    internal static int TransposedRecordLimit(int dataColumnCount)
        => Math.Clamp(MaxTransposedCells / Math.Max(1, dataColumnCount), 1, MaxTransposedRecords);

    private static bool IsHiddenGridColumn(string columnName) => columnName is "__RowNumber" or "__SourceFile";

    private bool _isTransposed;
    private bool _transposeRefreshQueued;
    private DataView? _transposeWatchedView;

    private void OnTransposeClick(object sender, RoutedEventArgs e) => SetTransposed(!_isTransposed);

    private void SetTransposed(bool transposed)
    {
        _isTransposed = transposed;
        TransposeMenuItem.IsChecked = transposed;
        TransposeButton.Content = transposed ? "⇄ Show as Rows" : "⇄ Transpose";
        TransposeButton.ToolTip = transposed
            ? "Return to the normal grid, one record per row"
            : "Swap rows and columns: show each column as a row and each record as a column";

        if (transposed)
        {
            RebuildTransposedGrid();
            DataGrid.Visibility = Visibility.Collapsed;
            TransposedDataGrid.Visibility = Visibility.Visible;
            StatusText.Text = "Transposed: columns are shown as rows (read-only)";
        }
        else
        {
            TransposedDataGrid.Visibility = Visibility.Collapsed;
            TransposedDataGrid.ItemsSource = null;
            TransposedDataGrid.Columns.Clear();
            TransposeStatusText.Text = string.Empty;
            DataGrid.Visibility = Visibility.Visible;
            StatusText.Text = "Showing records as rows";
        }

        // The selection stats describe the main grid's selection, which is hidden while transposed.
        QueueSelectionStatsUpdate();
    }

    /// <summary>
    /// Called whenever the main grid gets a new view. Watches it so filter, search, sort and
    /// edit changes reach the transposed copy while it is showing.
    /// </summary>
    private void OnGridViewReplacedForTranspose()
    {
        if (_transposeWatchedView != null)
            _transposeWatchedView.ListChanged -= OnTransposeSourceListChanged;

        _transposeWatchedView = _dataView;
        if (_transposeWatchedView != null)
            _transposeWatchedView.ListChanged += OnTransposeSourceListChanged;

        if (_isTransposed)
            QueueTransposedRefresh();
    }

    private void OnTransposeSourceListChanged(object? sender, ListChangedEventArgs e)
    {
        if (_isTransposed)
            QueueTransposedRefresh();
    }

    /// <summary>
    /// A filter or bulk edit raises one ListChanged per row; rebuild once after they settle.
    /// </summary>
    private void QueueTransposedRefresh()
    {
        if (_transposeRefreshQueued)
            return;

        _transposeRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _transposeRefreshQueued = false;
            if (_isTransposed)
                RebuildTransposedGrid();
        });
    }

    private void RebuildTransposedGrid()
    {
        TransposedDataGrid.ItemsSource = null;
        TransposedDataGrid.Columns.Clear();

        if (_dataView == null || _originalData == null)
        {
            TransposeStatusText.Text = "No data loaded";
            return;
        }

        var schemaTypes = _lastSchemaInfo?.Columns
            .GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => g.First().Type) ?? new Dictionary<string, string>();

        var dataColumnCount = _originalData.Columns.Cast<DataColumn>().Count(c => !IsHiddenGridColumn(c.ColumnName) && !_hiddenColumns.Contains(c.ColumnName));
        var recordLimit = TransposedRecordLimit(dataColumnCount);
        var transposed = BuildTransposedTable(_dataView, recordLimit, schemaTypes, out var recordLabels, _hiddenColumns);

        TransposedDataGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Column",
            Binding = new Binding($"[{TransposedNameColumn}]"),
            FontWeight = FontWeights.SemiBold,
            MinWidth = 120,
            Width = DataGridLength.Auto
        });
        TransposedDataGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Type",
            Binding = new Binding($"[{TransposedTypeColumn}]"),
            Foreground = ThemeBrushes.TextSecondary,
            MinWidth = 70,
            Width = DataGridLength.Auto,
            Visibility = _transposedTypeColumnHidden ? Visibility.Collapsed : Visibility.Visible
        });
        TransposedDataGrid.FrozenColumnCount = 2;

        for (int i = 0; i < recordLabels.Count; i++)
        {
            TransposedDataGrid.Columns.Add(new DataGridTextColumn
            {
                Header = recordLabels[i],
                Binding = new Binding($"[{TransposedRecordColumn(i)}]"),
                MinWidth = 80,
                MaxWidth = 400,
                Width = DataGridLength.Auto
            });
        }

        TransposedDataGrid.ItemsSource = transposed.DefaultView;

        var shown = recordLabels.Count;
        var total = _dataView.Count;
        var wideNote = recordLimit < MaxTransposedRecords
            ? $" ({dataColumnCount:N0} columns, so fewer records fit)"
            : string.Empty;
        TransposeStatusText.Text = total > shown
            ? $"Transposed (read-only): showing the first {shown:N0} of {total:N0} records as columns{wideNote}. Filter or search to narrow the records."
            :$"Transposed (read-only): {shown:N0} record{(shown == 1 ? "" : "s")} as columns, {transposed.Rows.Count:N0} columns as rows";
    }

    internal const string TransposedNameColumn = "__Column";
    internal const string TransposedTypeColumn = "__Type";
    internal static string TransposedRecordColumn(int index) => $"r{index}";

    /// <summary>
    /// Builds the transposed copy of <paramref name="view"/>: one row per data column, holding that
    /// column's name, type and the display text of its value in each of the first
    /// <paramref name="maxRecords"/> records, in view order. Record columns are named r0, r1, …
    /// because row numbers can repeat after duplicating rows; <paramref name="recordLabels"/> holds
    /// each record's header text (its row number when the data has one).
    /// </summary>
    internal static DataTable BuildTransposedTable(
        DataView view,
        int maxRecords,
        IReadOnlyDictionary<string, string> schemaTypes,
        out List<string> recordLabels,
        IReadOnlySet<string>? hiddenColumns = null)
    {
        var source = view.Table ?? throw new ArgumentException("The view has no table.", nameof(view));
        var hasRowNumber = source.Columns.Contains("__RowNumber");
        var recordCount = Math.Min(view.Count, Math.Max(0, maxRecords));

        var result = new DataTable();
        result.Columns.Add(TransposedNameColumn, typeof(string));
        result.Columns.Add(TransposedTypeColumn, typeof(string));

        recordLabels = new List<string>(recordCount);
        for (int r = 0; r < recordCount; r++)
        {
            result.Columns.Add(TransposedRecordColumn(r), typeof(string));
            var rowNumber = hasRowNumber ? view[r]["__RowNumber"] : null;
            recordLabels.Add(rowNumber is null or DBNull
                ? $"#{r + 1}"
                : $"#{DuckDbValueHelper.ToDisplayString(rowNumber)}");
        }

        result.BeginLoadData();
        foreach (DataColumn column in source.Columns)
        {
            if (IsHiddenGridColumn(column.ColumnName) || hiddenColumns?.Contains(column.ColumnName) == true)
                continue;

            var values = new object[recordCount + 2];
            values[0] = column.ColumnName;
            values[1] = schemaTypes.TryGetValue(column.ColumnName, out var type) ? type : column.DataType.Name;
            for (int r = 0; r < recordCount; r++)
                values[r + 2] = DuckDbValueHelper.ToDisplayString(view[r][column.ColumnName]);

            result.Rows.Add(values);
        }
        result.EndLoadData();

        return result;
    }
}
