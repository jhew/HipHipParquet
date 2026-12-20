using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HipHipParquet.Models;
using HipHipParquet.Services;

namespace HipHipParquet.Views;

/// <summary>
/// Active filters as chips above the grid, so nobody forgets a filter is on. ✕ removes one; Keep
/// turns a value filter into a recipe step by removing the rows it hides (undoable), so the same
/// slice can be repeated on the next file.
/// </summary>
public partial class MainWindow
{
    /// <summary>How a column filter reads on its chip, and the values a recipe step would use.</summary>
    internal sealed record FilterChipInfo(
        string Label,
        string ToolTip,
        IReadOnlyList<string> Values,
        bool IncludeBlank,
        bool Exclude);

    private const int MaxChipValueLength = 30;

    /// <summary>
    /// Describes <paramref name="state"/> for a chip. A filter that leaves out only a few of the
    /// known values reads as an exclusion ("status ≠ closed"); one that keeps a few reads as a
    /// list ("status = open, pending"); anything else as a count ("status: 12 values").
    /// </summary>
    internal static FilterChipInfo DescribeColumnFilter(string columnName, ColumnFilterState state)
    {
        var selected = state.SelectedValues;
        var known = state.AllValues;

        static string Show(string value)
        {
            if (value == BlankDisplayValue)
                return "(blank)";
            return value.Length > MaxChipValueLength ? value[..(MaxChipValueLength - 1)] + "…" : value;
        }

        static string List(IEnumerable<string> values)
        {
            var list = values.ToList();
            var shown = string.Join("\n", list.Take(20).Select(v => "  " + (v == BlankDisplayValue ? "(blank)" : v)));
            return list.Count > 20 ? shown + $"\n  … and {list.Count - 20:N0} more" : shown;
        }

        static (List<string> Values, bool Blank) Split(IEnumerable<string> values)
        {
            var list = values.ToList();
            return (list.Where(v => v != BlankDisplayValue).ToList(), list.Contains(BlankDisplayValue));
        }

        if (selected.Count == 0)
            return new FilterChipInfo($"{columnName}: no values", $"{columnName}: every value is unticked, so no rows show", [], false, false);

        var excluded = known.Count > 0 && !state.IsTruncated
            ? known.Where(value => !selected.Contains(value)).ToList()
            : [];
        if (excluded.Count > 0 && excluded.Count <= 3 && excluded.Count < selected.Count)
        {
            var (values, blank) = Split(excluded);
            return new FilterChipInfo(
                $"{columnName} ≠ {string.Join(", ", excluded.Select(Show))}",
                $"Hiding rows where {columnName} is:\n{List(excluded)}",
                values, blank, Exclude: true);
        }

        var ordered = known.Count > 0
            ? known.Where(selected.Contains).Concat(selected.Where(v => !known.Contains(v))).ToList()
            : selected.Order(StringComparer.Ordinal).ToList();
        var (keep, keepBlank) = Split(ordered);
        var label = ordered.Count switch
        {
            1 when ordered[0] == BlankDisplayValue => $"{columnName} is blank",
            <= 3 => $"{columnName} = {string.Join(", ", ordered.Select(Show))}",
            _ => $"{columnName}: {ordered.Count:N0} values"
        };
        return new FilterChipInfo(label, $"Showing rows where {columnName} is:\n{List(ordered)}", keep, keepBlank, Exclude: false);
    }

    private void UpdateFilterChips()
    {
        FilterChipsPanel.Children.Clear();

        var columnOrder = GetDataColumnNamesInDisplayOrder()
            .Select((name, index) => (name, index))
            .ToDictionary(p => p.name, p => p.index, StringComparer.Ordinal);
        var active = _columnFilters
            .Where(kvp => kvp.Value.IsActive)
            .OrderBy(kvp => columnOrder.TryGetValue(kvp.Key, out var index) ? index : int.MaxValue)
            .ToList();

        var canKeep = CanEditCurrentWorkingSet();
        foreach (var (columnName, state) in active)
        {
            var info = DescribeColumnFilter(columnName, state);
            FilterChipsPanel.Children.Add(CreateFilterChip(
                info.Label,
                info.ToolTip + "\n\nClick ✕ to remove this filter.",
                () => ClearColumnFilter(columnName),
                canKeep && state.SelectedValues.Count > 0 ? () => KeepFilterAsRecipeStep(columnName) : null));
        }

        var search = GlobalSearchBox.Text?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            FilterChipsPanel.Children.Add(CreateFilterChip(
                $"Search: “{(search.Length > MaxChipValueLength ? search[..(MaxChipValueLength - 1)] + "…" : search)}”",
                $"Showing rows where any column contains “{search}”.\n\nClick ✕ to clear the search.",
                ClearGlobalSearch,
                null));
        }

        if (FilterChipsPanel.Children.Count > 1)
        {
            var clearAll = new Button
            {
                Content = "Clear all",
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 6, 4),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = ThemeBrushes.AccentText,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Remove every filter and the search"
            };
            clearAll.Click += OnClearAllFiltersClick;
            FilterChipsPanel.Children.Add(clearAll);
        }

        FilterChipsPanel.Visibility = FilterChipsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border CreateFilterChip(string label, string toolTip, Action remove, Action? keep)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = ThemeBrushes.InfoText,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = toolTip
        });

        Button ChipButton(string text, string tip)
        {
            var button = new Button
            {
                Content = text,
                FontSize = 11,
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(4, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = ThemeBrushes.InfoText,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tip
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            return button;
        }

        if (keep != null)
        {
            var keepButton = ChipButton("Keep", "Keep this filter as a recipe step: remove the rows it hides (Ctrl+Z undoes it) and add the step to File ▸ Recipe");
            keepButton.FontWeight = FontWeights.SemiBold;
            keepButton.Click += (_, _) => keep();
            content.Children.Add(keepButton);
        }

        var removeButton = ChipButton("✕", $"Remove filter: {label}");
        removeButton.Click += (_, _) => remove();
        content.Children.Add(removeButton);

        return new Border
        {
            Background = ThemeBrushes.InfoBg,
            BorderBrush = ThemeBrushes.Info,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 2, 4, 2),
            Margin = new Thickness(0, 0, 6, 4),
            Child = content
        };
    }

    private void ClearColumnFilter(string columnName)
    {
        if (!_columnFilters.TryGetValue(columnName, out var state) || !state.IsActive)
            return;

        state.SelectedValues = new HashSet<string>(state.AllValues);
        state.IsActive = false;
        UpdateFilterIndicator(columnName);
        ApplyAllFilters();
        StatusText.Text = $"Removed the filter on {columnName}";
    }

    private void ClearGlobalSearch()
    {
        // Detach TextChanged so the debounce doesn't apply the filters a second time.
        GlobalSearchBox.TextChanged -= OnGlobalSearchTextChanged;
        GlobalSearchBox.Text = string.Empty;
        GlobalSearchBox.TextChanged += OnGlobalSearchTextChanged;
        ApplyAllFilters();
        StatusText.Text = "Cleared the search";
    }

    /// <summary>
    /// Makes a column filter permanent: removes the loaded rows it hides, as an undoable edit, and
    /// records it in the recipe. When the values can be matched the same way in DuckDB (text
    /// columns, or keys read from DuckDB) the step is a rule that runs on another file; otherwise
    /// it is listed as a hand edit.
    /// </summary>
    private void KeepFilterAsRecipeStep(string columnName)
    {
        if (_originalData == null || !CanEditCurrentWorkingSet())
        {
            StatusText.Text = "Keeping a filter needs an editable working set";
            return;
        }
        if (!_columnFilters.TryGetValue(columnName, out var state) || !state.IsActive)
            return;

        CommitPendingGridEdits();

        var condition = BuildColumnFilterCondition(columnName, state);
        List<DataRowView> keepRows;
        try
        {
            var view = new DataView(_originalData) { RowFilter = condition ?? string.Empty };
            keepRows = view.Cast<DataRowView>().ToList();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Couldn't apply the filter on {columnName}: {UserFacingError.Describe(ex)}";
            return;
        }

        var removeCount = _originalData.Rows.Count - keepRows.Count;
        var info = DescribeColumnFilter(columnName, state);
        if (removeCount <= 0)
        {
            StatusText.Text = $"The filter on {columnName} hides none of the loaded rows; nothing to remove";
            return;
        }

        var step = CreateFilterRecipeStep(columnName, state, info);
        var answer = MessageBox.Show(this,
            $"Remove the {removeCount:N0} loaded row{(removeCount == 1 ? string.Empty : "s")} this filter hides, and add this step to the recipe?\n\n" +
            $"    {step.Description}\n\n" +
            "The filter chip goes away, since those rows are gone. Undo (Ctrl+Z) brings them back.",
            "Keep Filter as a Step",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        var rowCountBefore = _originalData.Rows.Count;
        ExecuteUndoableMutation(
            actionDescription: step.Description,
            mutation: () => DataTableEditHelper.KeepOnlyRows(_originalData, keepRows, RowNumberColumnName),
            successMessageFactory: removed => $"Removed {removed:N0} row{(removed == 1 ? string.Empty : "s")} and added the step to the recipe",
            structuralChange: true,
            clearSelection: true,
            recipeSteps: [step]);

        if (_originalData.Rows.Count == rowCountBefore)
            return; // the edit failed or changed nothing; leave the filter as it was

        var status = StatusText.Text;
        state.SelectedValues = new HashSet<string>(state.AllValues);
        state.IsActive = false;
        UpdateFilterIndicator(columnName);
        ApplyAllFilters();
        StatusText.Text = status;
    }

    private RecipeStep CreateFilterRecipeStep(string columnName, ColumnFilterState state, FilterChipInfo info)
    {
        var dataType = _originalData?.Columns[columnName]?.DataType;
        var isWholeNumber = dataType == typeof(int) || dataType == typeof(long) || dataType == typeof(short) || dataType == typeof(byte)
            || dataType == typeof(uint) || dataType == typeof(ulong) || dataType == typeof(ushort) || dataType == typeof(sbyte);

        // A rule compares CAST(col AS VARCHAR) in DuckDB, so the values must be DuckDB's text: keys
        // read from DuckDB are, and so is the .NET text of VARCHAR columns and whole numbers.
        var matchesInDuckDb = state.KeysAreDuckDbText || isWholeNumber || IsTextColumnInSource(columnName);
        var rule = RecipeExporter.CreateFilterRule(_workingSetAlias ?? "grid", columnName, info.Values.ToList(), info.IncludeBlank, info.Exclude);
        if (_workingSetAlias != null && matchesInDuckDb)
            return rule;

        // Same wording, but listed as a hand edit: the values may not match the same way elsewhere.
        return CreateManualRecipeStep(rule.Description);
    }
}
