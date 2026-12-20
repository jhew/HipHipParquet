using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HipHipParquet.Services;

namespace HipHipParquet.Views;

/// <summary>
/// Column layout for wide tables: hide and show columns, pin key columns on the left, jump to a
/// column by fuzzy name (Ctrl+G), and hide every empty or single-value column in one click. All
/// view-level: hiding or pinning never changes the data or what is saved.
/// </summary>
public partial class MainWindow
{
    /// <summary>Data columns the user has hidden. The # column can't be hidden.</summary>
    private readonly HashSet<string> _hiddenColumns = new(StringComparer.Ordinal);

    /// <summary>Pinned data columns, in the order they sit after #.</summary>
    private readonly List<string> _pinnedColumns = [];

    /// <summary>The file or source the layout belongs to; opening another one starts fresh.</summary>
    private string? _columnLayoutSource;

    /// <summary>Hides the Type column of the transposed view.</summary>
    private bool _transposedTypeColumnHidden;

    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private const string EyeGlyph = "";
    private const string HiddenGlyph = "";
    private const string PinGlyph = "";
    private const string UnpinGlyph = "";

    private DataGridColumn? FindDataGridColumn(string columnName)
        => DataGrid.Columns.FirstOrDefault(column => column.SortMemberPath == columnName);

    private List<string> GetDataColumnNamesInDisplayOrder()
        => DataGrid.Columns
            .OrderBy(column => column.DisplayIndex)
            .Select(GetBoundColumnName)
            .Where(name => !string.IsNullOrEmpty(name) && name is not (RowNumberColumnName or SourceFileColumnName))
            .Cast<string>()
            .ToList();

    /// <summary>
    /// Reapplies hidden and pinned columns after the grid's columns are rebuilt (a reload, Load
    /// More, a theme switch). A different file or source starts with every column shown.
    /// </summary>
    private void ApplyColumnLayout()
    {
        var source = _activeNotebookSourceAlias ?? _currentFilePath;
        if (!string.Equals(source, _columnLayoutSource, StringComparison.OrdinalIgnoreCase))
        {
            _hiddenColumns.Clear();
            _pinnedColumns.Clear();
            _columnLayoutSource = source;
        }

        var existing = GetDataColumnNamesInDisplayOrder().ToHashSet(StringComparer.Ordinal);
        _hiddenColumns.RemoveWhere(name => !existing.Contains(name));
        _pinnedColumns.RemoveAll(name => !existing.Contains(name));

        foreach (var column in DataGrid.Columns)
        {
            if (GetBoundColumnName(column) is { } name && _hiddenColumns.Contains(name))
                column.Visibility = Visibility.Collapsed;
        }

        ApplyPinnedOrder();
        UpdateColumnsButton();
    }

    /// <summary>
    /// Replaces the hidden and pinned columns with a saved view's; names not in this data are
    /// skipped. A null list (a view saved before that field existed) keeps the current layout
    /// for it, rather than un-hiding or unpinning everything.
    /// </summary>
    private void ApplySavedColumnLayout(IEnumerable<string>? hidden, IEnumerable<string>? pinned)
    {
        if (hidden == null && pinned == null)
            return;

        var existing = GetDataColumnNamesInDisplayOrder().ToHashSet(StringComparer.Ordinal);

        if (pinned != null)
        {
            // Unpin first, back to where they'd sit after the pinned block, so the new pins land in order.
            foreach (var name in _pinnedColumns.ToList())
            {
                if (FindDataGridColumn(name) is { } column)
                    column.DisplayIndex = Math.Min(_pinnedColumns.Count, DataGrid.Columns.Count - 1);
            }
            _pinnedColumns.Clear();
            _pinnedColumns.AddRange(pinned.Where(existing.Contains).Distinct(StringComparer.Ordinal));
        }

        if (hidden != null)
        {
            _hiddenColumns.Clear();
            foreach (var name in hidden.Where(existing.Contains))
                _hiddenColumns.Add(name);
        }
        foreach (var column in DataGrid.Columns)
        {
            column.Visibility = GetBoundColumnName(column) is { } name && _hiddenColumns.Contains(name)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        ApplyPinnedOrder();
        OnColumnLayoutChanged();
    }

    private void ApplyPinnedOrder()
    {
        if (DataGrid.Columns.FirstOrDefault(column => column.SortMemberPath == RowNumberColumnName) is { } rowNumber)
            rowNumber.DisplayIndex = 0;

        for (var i = 0; i < _pinnedColumns.Count; i++)
        {
            if (FindDataGridColumn(_pinnedColumns[i]) is { } column)
                column.DisplayIndex = Math.Min(1 + i, DataGrid.Columns.Count - 1);
        }

        DataGrid.FrozenColumnCount = _pinnedColumns.Count == 0 ? 0 : 1 + _pinnedColumns.Count;
    }

    private void UpdateColumnsButton()
    {
        ColumnsButton.Content = _hiddenColumns.Count == 0
            ? "☰ Columns"
            : $"☰ Columns ({_hiddenColumns.Count:N0} hidden)";
    }

    /// <summary>Refreshes everything that shows column visibility after a hide, show or pin.</summary>
    private void OnColumnLayoutChanged()
    {
        UpdateColumnsButton();
        RenderSchemaPanel();
        if (_isTransposed)
            RebuildTransposedGrid();
        QueueSelectionStatsUpdate();
    }

    private void SetColumnHidden(string columnName, bool hidden, bool announce = true)
    {
        if (FindDataGridColumn(columnName) is not { } column || columnName == RowNumberColumnName)
            return;

        if (hidden)
            _hiddenColumns.Add(columnName);
        else
            _hiddenColumns.Remove(columnName);

        column.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        OnColumnLayoutChanged();

        if (announce)
        {
            StatusText.Text = hidden
                ? $"Hid column {columnName}. Columns ▸ Show All brings it back."
                : $"Showing column {columnName}";
        }
    }

    private void ShowAllColumns()
    {
        if (_hiddenColumns.Count == 0)
        {
            StatusText.Text = "All columns are already showing";
            return;
        }

        var count = _hiddenColumns.Count;
        _hiddenColumns.Clear();
        foreach (var column in DataGrid.Columns)
            column.Visibility = Visibility.Visible;
        OnColumnLayoutChanged();
        StatusText.Text = $"Showing all columns ({count:N0} were hidden)";
    }

    private void OnShowAllColumnsClick(object sender, RoutedEventArgs e) => ShowAllColumns();

    private void TogglePinnedColumn(string columnName)
    {
        if (FindDataGridColumn(columnName) is not { } column)
            return;

        if (_pinnedColumns.Remove(columnName))
        {
            // Just after the pinned block, so it stays where the user was looking.
            column.DisplayIndex = Math.Min(1 + _pinnedColumns.Count, DataGrid.Columns.Count - 1);
            ApplyPinnedOrder();
            StatusText.Text = $"Unpinned {columnName}";
        }
        else
        {
            if (_hiddenColumns.Contains(columnName))
            {
                _hiddenColumns.Remove(columnName);
                column.Visibility = Visibility.Visible;
            }

            _pinnedColumns.Add(columnName);
            ApplyPinnedOrder();
            StatusText.Text = $"Pinned {columnName}: it stays on the left while you scroll";
        }

        OnColumnLayoutChanged();
    }

    // ── Context menu and header popup entries ─────────────────────────────

    private string? _contextMenuColumn;

    private void UpdateColumnLayoutContextMenuItems(string? columnName)
    {
        _contextMenuColumn = columnName;
        PinColumnContextMenuItem.IsEnabled = columnName != null;
        HideColumnContextMenuItem.IsEnabled = columnName != null;
        if (columnName == null)
        {
            PinColumnContextMenuItem.Header = "Pin Column";
            HideColumnContextMenuItem.Header = "Hide Column";
            return;
        }

        var label = EscapeMenuHeaderText(columnName);
        PinColumnContextMenuItem.Header = _pinnedColumns.Contains(columnName) ? $"Unpin Column {label}" : $"Pin Column {label}";
        HideColumnContextMenuItem.Header = $"Hide Column {label}";
    }

    private void OnContextPinColumnClick(object sender, RoutedEventArgs e)
    {
        if (_contextMenuColumn != null)
            TogglePinnedColumn(_contextMenuColumn);
    }

    private void OnContextHideColumnClick(object sender, RoutedEventArgs e)
    {
        if (_contextMenuColumn != null)
            SetColumnHidden(_contextMenuColumn, hidden: true);
    }

    /// <summary>Pin and Hide buttons for a column header's filter popup.</summary>
    private FrameworkElement CreateColumnLayoutButtonsPanel(string columnName, Popup popup)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };

        Button Make(string glyph, string text, Action action)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 12, Margin = new Thickness(0, 1, 8, 0) });
            content.Children.Add(new TextBlock { Text = text });
            var button = new Button
            {
                Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 4, 6, 4),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                FontSize = 12
            };
            button.Click += (_, _) =>
            {
                popup.IsOpen = false;
                action();
            };
            return button;
        }

        var pinned = _pinnedColumns.Contains(columnName);
        panel.Children.Add(Make(pinned ? UnpinGlyph : PinGlyph, pinned ? "Unpin Column" : "Pin Column", () => TogglePinnedColumn(columnName)));
        panel.Children.Add(Make(HiddenGlyph, "Hide Column", () => SetColumnHidden(columnName, hidden: true)));
        panel.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 4) });
        return panel;
    }

    /// <summary>A Schema Explorer row: the jump button, then show/hide and pin toggles.</summary>
    private FrameworkElement CreateSchemaColumnRow(string columnName, Button jumpButton)
    {
        var hidden = _hiddenColumns.Contains(columnName);
        var pinned = _pinnedColumns.Contains(columnName);

        Button Toggle(string glyph, string tip, bool active, Action action)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 11 },
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Margin = new Thickness(1, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Foreground = active ? ThemeBrushes.Accent : ThemeBrushes.TextMuted,
                ToolTip = tip,
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => action();
            return button;
        }

        var row = new DockPanel { LastChildFill = true };
        var pin = Toggle(pinned ? UnpinGlyph : PinGlyph, pinned ? $"Unpin {columnName}" : $"Pin {columnName} on the left of the grid", pinned,
            () => TogglePinnedColumn(columnName));
        var eye = Toggle(hidden ? HiddenGlyph : EyeGlyph, hidden ? $"Show {columnName} in the grid" : $"Hide {columnName} in the grid", false,
            () => SetColumnHidden(columnName, !_hiddenColumns.Contains(columnName)));
        if (hidden)
            eye.Foreground = ThemeBrushes.Warning;
        DockPanel.SetDock(eye, Dock.Right);
        DockPanel.SetDock(pin, Dock.Right);
        row.Children.Add(eye);
        row.Children.Add(pin);

        if (hidden && jumpButton.Content is TextBlock label)
        {
            label.Foreground = ThemeBrushes.TextMuted;
            label.FontStyle = FontStyles.Italic;
            jumpButton.ToolTip = $"{columnName} is hidden. Click to show it and jump to it.";
        }
        row.Children.Add(jumpButton);
        return row;
    }

    // ── Hide empty and single-value columns ───────────────────────────────

    private void OnHideUninformativeColumnsClick(object sender, RoutedEventArgs e) => HideUninformativeColumns();

    private void HideUninformativeColumns()
    {
        if (_originalData == null)
        {
            StatusText.Text = "No data loaded";
            return;
        }

        var candidates = GetDataColumnNamesInDisplayOrder()
            .Where(name => !_hiddenColumns.Contains(name) && !_pinnedColumns.Contains(name))
            .ToList();
        var (empty, singleValue) = FindUninformativeColumns(_originalData, candidates);
        if (empty.Count + singleValue.Count == 0)
        {
            StatusText.Text = _originalData.Rows.Count < 2
                ? "No empty columns to hide"
                : "No empty or single-value columns to hide";
            return;
        }

        foreach (var name in empty.Concat(singleValue))
        {
            _hiddenColumns.Add(name);
            if (FindDataGridColumn(name) is { } column)
                column.Visibility = Visibility.Collapsed;
        }
        OnColumnLayoutChanged();

        var parts = new List<string>();
        if (empty.Count > 0)
            parts.Add($"{empty.Count:N0} empty");
        if (singleValue.Count > 0)
            parts.Add($"{singleValue.Count:N0} single-value");
        var basis = _totalRowCount > _originalData.Rows.Count
            ? $", judged on the {_originalData.Rows.Count:N0} loaded rows"
            : string.Empty;
        StatusText.Text = $"Hid {string.Join(" and ", parts)} column{(empty.Count + singleValue.Count == 1 ? string.Empty : "s")}{basis}. Columns ▸ Show All brings them back.";
    }

    /// <summary>
    /// Columns of <paramref name="table"/> that tell you nothing in the loaded rows: empty ones
    /// (every value NULL, empty or whitespace) and single-value ones (every row the same value).
    /// With fewer than two rows every column has a single value, so only empty ones are reported.
    /// </summary>
    internal static (List<string> Empty, List<string> SingleValue) FindUninformativeColumns(DataTable table, IEnumerable<string> columnNames)
    {
        var empty = new List<string>();
        var single = new List<string>();
        var rows = table.Rows;

        foreach (var name in columnNames)
        {
            if (!table.Columns.Contains(name))
                continue;

            var column = table.Columns[name]!;
            var allBlank = true;
            var allSame = true;
            string? first = null;
            for (var i = 0; i < rows.Count; i++)
            {
                var value = rows[i][column];
                var blank = value is DBNull || value is string text && string.IsNullOrWhiteSpace(text);
                allBlank &= blank;

                // NULL and blank text count as one more value: "A" or NULL is two values.
                var key = blank ? "\u0000blank" : DuckDbValueHelper.ToComparisonString(value);
                if (first == null)
                    first = key;
                else if (!string.Equals(first, key, StringComparison.Ordinal))
                    allSame = false;

                if (!allBlank && !allSame)
                    break;
            }

            if (allBlank)
                empty.Add(name);
            else if (allSame && rows.Count >= 2)
                single.Add(name);
        }

        return (empty, single);
    }

    // ── Columns popup ─────────────────────────────────────────────────────

    private void OnColumnsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_originalData == null)
        {
            StatusText.Text = "No data loaded";
            return;
        }

        var popup = CreateToolPopup(ColumnsButton, 340, out var panel);

        panel.Children.Add(new TextBlock
        {
            Text = "Columns",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 2)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Untick to hide. Pinned columns stay on the left while you scroll.",
            Foreground = ThemeBrushes.TextSecondary,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });

        var search = new TextBox { Padding = new Thickness(4, 3, 4, 3), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetName(search, "Find a column");
        panel.Children.Add(search);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var showAll = new Button { Content = "Show All", Style = (Style)FindResource("AppToolButton") };
        var hideEmpty = new Button { Content = "Hide Empty & Single-Value", Style = (Style)FindResource("AppToolButton") };
        actions.Children.Add(showAll);
        actions.Children.Add(hideEmpty);
        panel.Children.Add(actions);

        if (_isTransposed)
        {
            var typeToggle = new CheckBox
            {
                Content = "Show the Type column (transposed view)",
                IsChecked = !_transposedTypeColumnHidden,
                Margin = new Thickness(2, 0, 0, 6)
            };
            typeToggle.Click += (_, _) =>
            {
                _transposedTypeColumnHidden = typeToggle.IsChecked != true;
                if (TransposedDataGrid.Columns.Count > 1)
                    TransposedDataGrid.Columns[1].Visibility = _transposedTypeColumnHidden ? Visibility.Collapsed : Visibility.Visible;
            };
            panel.Children.Add(typeToggle);
        }

        var list = new StackPanel();
        panel.Children.Add(new ScrollViewer
        {
            Content = list,
            MaxHeight = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        var types = _lastSchemaInfo?.Columns
            .GroupBy(c => c.Name)
            .ToDictionary(g => g.Key, g => g.First().Type) ?? new Dictionary<string, string>();

        void Render()
        {
            list.Children.Clear();
            var names = ColumnFuzzyMatcher.Rank(search.Text, GetDataColumnNamesInDisplayOrder(), int.MaxValue);
            if (names.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = "No columns match.", Foreground = ThemeBrushes.TextMuted, Margin = new Thickness(4) });
                return;
            }

            foreach (var name in names)
            {
                var columnName = name;
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };

                var pinned = _pinnedColumns.Contains(columnName);
                var pin = new ToggleButton
                {
                    Content = new TextBlock { Text = pinned ? UnpinGlyph : PinGlyph, FontFamily = new FontFamily(IconFont), FontSize = 11 },
                    IsChecked = pinned,
                    Width = 24,
                    Height = 22,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = pinned ? ThemeBrushes.Accent : ThemeBrushes.TextMuted,
                    Cursor = Cursors.Hand,
                    ToolTip = pinned ? $"Unpin {columnName}" : $"Pin {columnName} on the left"
                };
                System.Windows.Automation.AutomationProperties.SetName(pin, pinned ? $"Unpin {columnName}" : $"Pin {columnName}");
                pin.Click += (_, _) =>
                {
                    TogglePinnedColumn(columnName);
                    Render();
                };
                DockPanel.SetDock(pin, Dock.Right);
                row.Children.Add(pin);

                var icon = GetTypeIcon(types.TryGetValue(columnName, out var type) ? type : "unknown");
                var check = new CheckBox
                {
                    IsChecked = !_hiddenColumns.Contains(columnName),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Content = new TextBlock { Text = $"{icon} {columnName}", TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = type != null ? $"{columnName} ({type})" : columnName
                };
                check.Click += (_, _) => SetColumnHidden(columnName, check.IsChecked != true);
                row.Children.Add(check);

                list.Children.Add(row);
            }
        }

        showAll.Click += (_, _) => { ShowAllColumns(); Render(); };
        hideEmpty.Click += (_, _) => { HideUninformativeColumns(); Render(); };
        search.TextChanged += (_, _) => Render();
        Render();

        popup.Opened += (_, _) => search.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            search.Focus();
            Keyboard.Focus(search);
        });
        popup.IsOpen = true;
    }

    /// <summary>A popup card like the column filter's, anchored below <paramref name="anchor"/>.</summary>
    private static Popup CreateToolPopup(UIElement anchor, double width, out StackPanel content)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };

        content = new StackPanel();
        popup.Child = new Border
        {
            Background = ThemeBrushes.Card,
            BorderBrush = ThemeBrushes.BorderNeutral,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Width = width,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 8,
                Opacity = 0.2,
                ShadowDepth = 2,
                Color = Colors.Black
            },
            Child = content
        };
        return popup;
    }

    // ── Go to column or row (Ctrl+G) ──────────────────────────────────────

    private sealed record GoToTarget(string Label, string? Column, int? Row)
    {
        public override string ToString() => Label;
    }

    private void OnGoToButtonClick(object sender, RoutedEventArgs e) => ShowGoToPopup();

    /// <summary>
    /// One box for both jumps: type part of a column name to jump to it (fuzzy, so "cstnm" finds
    /// customer_name), or a number to jump to that row.
    /// </summary>
    private void ShowGoToPopup()
    {
        if (_originalData == null || _dataView == null)
            return;

        var popup = CreateToolPopup(GoToButton, 320, out var panel);
        panel.Children.Add(new TextBlock
        {
            Text = "Go To",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 2)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Type part of a column name, or a row number",
            Foreground = ThemeBrushes.TextSecondary,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var input = new TextBox { Padding = new Thickness(4, 3, 4, 3), FontSize = 12 };
        System.Windows.Automation.AutomationProperties.SetName(input, "Column name or row number");
        panel.Children.Add(input);

        var errorText = new TextBlock
        {
            Foreground = ThemeBrushes.Danger,
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        panel.Children.Add(errorText);

        var results = new ListBox
        {
            MaxHeight = 300,
            Margin = new Thickness(0, 6, 0, 0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            ItemContainerStyle = (Style)FindResource("ThemedListBoxItem")
        };
        System.Windows.Automation.AutomationProperties.SetName(results, "Matching columns");
        panel.Children.Add(results);

        var totalRows = _originalData.Rows.Count;
        var columnNames = GetDataColumnNamesInDisplayOrder();

        void Refresh()
        {
            errorText.Visibility = Visibility.Collapsed;
            var text = input.Text?.Trim() ?? string.Empty;
            var targets = new List<GoToTarget>();
            var isNumber = int.TryParse(text, out var rowNumber);
            var rowOutOfRange = isNumber && (rowNumber < 1 || rowNumber > totalRows);
            if (isNumber && !rowOutOfRange)
                targets.Add(new GoToTarget($"Row {rowNumber:N0}", null, rowNumber));

            foreach (var name in ColumnFuzzyMatcher.Rank(text, columnNames, 50))
                targets.Add(new GoToTarget(_hiddenColumns.Contains(name) ? $"{name}   (hidden)" : name, name, null));

            results.ItemsSource = targets;

            // A number past the last row was most likely meant as a row. Say so, and leave the
            // column matches unselected so Enter doesn't jump to one ("q12_score" for 12).
            if (rowOutOfRange)
            {
                errorText.Text = $"Enter a row number between 1 and {totalRows:N0}, or pick a column below";
                errorText.Visibility = Visibility.Visible;
            }
            else if (targets.Count > 0)
            {
                results.SelectedIndex = 0;
            }
        }

        void Activate()
        {
            if (results.SelectedItem is not GoToTarget target)
            {
                errorText.Text = int.TryParse(input.Text?.Trim(), out _)
                    ? $"Enter a row number between 1 and {totalRows:N0}, or part of a column name"
                    : "No column matches";
                errorText.Visibility = Visibility.Visible;
                return;
            }

            if (target.Row is { } row)
            {
                if (!TryGoToRow(row, out var error))
                {
                    errorText.Text = error;
                    errorText.Visibility = Visibility.Visible;
                    return;
                }
            }
            else if (target.Column != null)
            {
                JumpToColumn(target.Column);
            }

            popup.IsOpen = false;
        }

        input.TextChanged += (_, _) => Refresh();
        input.PreviewKeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case Key.Down when results.Items.Count > 0:
                    results.SelectedIndex = Math.Min(results.SelectedIndex + 1, results.Items.Count - 1);
                    results.ScrollIntoView(results.SelectedItem);
                    args.Handled = true;
                    break;
                case Key.Up when results.Items.Count > 0:
                    results.SelectedIndex = Math.Max(results.SelectedIndex - 1, 0);
                    results.ScrollIntoView(results.SelectedItem);
                    args.Handled = true;
                    break;
                case Key.Enter:
                    Activate();
                    args.Handled = true;
                    break;
                case Key.Escape:
                    popup.IsOpen = false;
                    args.Handled = true;
                    break;
            }
        };
        results.MouseUp += (_, args) =>
        {
            if (FindVisualParent<ListBoxItem>(args.OriginalSource as DependencyObject) != null)
                Activate();
        };
        results.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                Activate();
                args.Handled = true;
            }
        };

        Refresh();
        popup.Opened += (_, _) => input.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            input.Focus();
            Keyboard.Focus(input);
        });
        popup.IsOpen = true;
    }

    /// <summary>Scrolls the column into view and selects its cell in the current row; a hidden column is shown first.</summary>
    private void JumpToColumn(string columnName)
    {
        var wasHidden = _hiddenColumns.Contains(columnName);
        if (wasHidden)
            SetColumnHidden(columnName, hidden: false, announce: false);

        if (_isTransposed)
        {
            // Columns are rows while transposed, so jump to the row instead.
            var targetRow = TransposedDataGrid.Items.OfType<DataRowView>()
                .FirstOrDefault(r => Equals(r[TransposedNameColumn], columnName));
            if (targetRow == null)
                return;
            TransposedDataGrid.ScrollIntoView(targetRow);
            TransposedDataGrid.SelectedCells.Clear();
            TransposedDataGrid.SelectedCells.Add(new DataGridCellInfo(targetRow, TransposedDataGrid.Columns[0]));
            StatusText.Text = wasHidden ? $"Showing and jumped to column {columnName}" : $"Jumped to column {columnName}";
            return;
        }

        if (FindDataGridColumn(columnName) is not { } targetColumn || DataGrid.Items.Count == 0)
            return;

        var item = DataGrid.CurrentCell.Item is { } current && DataGrid.Items.Contains(current)
            ? current
            : DataGrid.Items[0];
        DataGrid.ScrollIntoView(item, targetColumn);
        var cell = new DataGridCellInfo(item, targetColumn);
        DataGrid.UnselectAllCells();
        DataGrid.UnselectAll();
        DataGrid.CurrentCell = cell;
        DataGrid.SelectedCells.Add(cell);
        DataGrid.Focus();

        StatusText.Text = wasHidden ? $"Showing and jumped to column {columnName}" : $"Jumped to column {columnName}";
    }
}
