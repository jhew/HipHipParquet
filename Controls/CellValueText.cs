using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HipHipParquet.Services;

namespace HipHipParquet.Controls;

/// <summary>
/// The text of one grid cell. Ordinary values render as plain text; values that look alike once
/// rendered (NULL, empty text, whitespace-only text) get distinct markers, and leading or trailing
/// whitespace and lost leading zeros are flagged. Display only: the value itself is untouched.
/// </summary>
public class CellValueText : TextBlock
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(object), typeof(CellValueText),
        new PropertyMetadata(null, (d, _) => ((CellValueText)d).Render()));

    /// <summary>The cell's raw value, bound from the row.</summary>
    public object? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>
    /// When the column holds fixed-width digit codes (ZIP, SKU, …), the usual digit count; shorter
    /// values are flagged as having possibly lost leading zeros.
    /// </summary>
    public int? ExpectedDigits { get; set; }

    /// <summary>View › Show Hidden Values. When off, cells render as plain text (NULL as blank).</summary>
    public static bool ShowMarkers { get; set; } = true;

    public CellValueText()
    {
        // WPF hands a DBNull source to the target as null, the property's default, so no change
        // callback runs for a NULL cell. Render once up front so NULL still gets its marker.
        Render();
    }

    private const string MutedBrush = "Brush.TextMuted";
    private const string WarningBrush = "Brush.Warning";

    public void Render()
    {
        ClearValue(ForegroundProperty);
        ClearValue(FontStyleProperty);
        ClearValue(OpacityProperty);
        ClearValue(ToolTipProperty);

        var value = Value;
        if (!ShowMarkers)
        {
            Text = Format(value);
            return;
        }

        switch (CellValueMarkers.Classify(value, out var leading, out var trailing))
        {
            case CellValueKind.Null:
                Text = "null";
                FontStyle = FontStyles.Italic;
                SetResourceReference(ForegroundProperty, MutedBrush);
                ToolTip = "NULL: no value";
                return;

            case CellValueKind.Empty:
                Text = "∅";
                SetResourceReference(ForegroundProperty, MutedBrush);
                Opacity = 0.6;
                ToolTip = "Empty text (\"\"), not NULL";
                return;

            case CellValueKind.WhitespaceOnly:
            {
                var text = (string)value!;
                Text = VisibleWhitespace(text, 12);
                SetResourceReference(ForegroundProperty, WarningBrush);
                ToolTip = $"Whitespace only: {text.Length} {CellValueMarkers.DescribeWhitespace(text, text.Length)}. Looks blank, but isn't NULL or empty.";
                return;
            }

            case CellValueKind.Padded:
            {
                var text = (string)value!;
                Inlines.Clear();
                if (leading > 0)
                    Inlines.Add(WarningRun(VisibleWhitespace(text[..leading], 8)));
                Inlines.Add(new Run(text[leading..^trailing]));
                if (trailing > 0)
                    Inlines.Add(WarningRun(VisibleWhitespace(text[^trailing..], 8)));
                ToolTip = $"{Capitalize(CellValueMarkers.DescribePadding(text, leading, trailing))}. Padding like this breaks joins and lookups.";
                return;
            }
        }

        Text = Format(value);
        if (ExpectedDigits is { } digits && CellValueMarkers.GetDigitCount(value) is { } actual && actual < digits)
        {
            // Pad the bare digits, not the formatted text: a decimal like 1234.00 or a
            // culture-formatted number is longer than its digit count.
            var bare = Convert.ToString(value is decimal m ? decimal.Truncate(m) : value, CultureInfo.InvariantCulture);
            SetResourceReference(ForegroundProperty, WarningBrush);
            ToolTip = $"Possibly lost leading zeros: most values in this column have {digits} digits, this one has {actual}. " +
                      $"Read as a number, {new string('0', digits - actual)}{bare} becomes {bare}.";
        }
    }

    private static Run WarningRun(string text)
    {
        var run = new Run(text);
        run.SetResourceReference(TextElement.ForegroundProperty, WarningBrush);
        return run;
    }

    /// <summary>Spaces as ·, tabs as →, other whitespace as °, at most <paramref name="max"/> characters.</summary>
    internal static string VisibleWhitespace(string whitespace, int max)
    {
        var sb = new StringBuilder();
        foreach (var ch in whitespace.Take(max))
            sb.Append(ch switch { ' ' => '·', '\t' => '→', _ => '°' });
        if (whitespace.Length > max)
            sb.Append('…');
        return sb.ToString();
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The text the grid has always shown for a value: NULL as blank, BLOBs as hex, the rest as the binding would convert them.</summary>
    private string Format(object? value)
    {
        switch (value)
        {
            case null or DBNull:
                return string.Empty;
            case string s:
                return s;
            case byte[] or System.IO.Stream:
                return DuckDbValueHelper.ToDisplayString(value);
        }

        var culture = Language?.GetSpecificCulture() ?? CultureInfo.CurrentCulture;
        if (value is IConvertible convertible)
            return convertible.ToString(culture);

        var converter = TypeDescriptor.GetConverter(value.GetType());
        return converter.CanConvertTo(typeof(string))
            ? converter.ConvertToString(null, culture, value) ?? string.Empty
            : value.ToString() ?? string.Empty;
    }
}
