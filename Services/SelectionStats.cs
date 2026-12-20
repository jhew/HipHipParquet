using System.Globalization;

namespace HipHipParquet.Services;

/// <summary>
/// Summary of a set of selected grid values, shown in the status bar: count, distinct, nulls and,
/// where the values allow it, sum, average, min and max. Like Excel's status bar, but with the
/// distinct and null counts an analyst asks about first.
/// </summary>
public sealed class SelectionStats
{
    /// <summary>Number of cells.</summary>
    public int Count { get; private init; }

    /// <summary>Distinct non-null values.</summary>
    public int Distinct { get; private init; }

    /// <summary>NULL cells.</summary>
    public int Nulls { get; private init; }

    /// <summary>Empty or whitespace-only text cells. Not NULL, but they look the same in most tools.</summary>
    public int Blanks { get; private init; }

    /// <summary>Cells holding a number; sum, average, min and max cover these only.</summary>
    public int NumericCount { get; private init; }

    public double? Sum { get; private init; }
    public double? Average { get; private init; }

    /// <summary>Smallest and largest value: numbers when there are any, otherwise dates.</summary>
    public object? Min { get; private init; }
    public object? Max { get; private init; }

    public static SelectionStats Compute(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var count = 0;
        var nulls = 0;
        var blanks = 0;
        var distinct = new HashSet<string>(StringComparer.Ordinal);

        var numericCount = 0;
        decimal decimalSum = 0;
        var decimalOverflowed = false;
        double doubleSum = 0;
        double? numMin = null, numMax = null;
        object? numMinValue = null, numMaxValue = null;

        DateTime? dateMin = null, dateMax = null;

        foreach (var value in values)
        {
            count++;
            if (value is null or DBNull)
            {
                nulls++;
                continue;
            }

            distinct.Add(DuckDbValueHelper.ToComparisonString(value));

            if (value is string text)
            {
                if (string.IsNullOrWhiteSpace(text))
                    blanks++;
                continue;
            }

            if (TryGetNumber(value, out var number, out var asDecimal))
            {
                numericCount++;
                doubleSum += number;
                if (!decimalOverflowed)
                {
                    if (asDecimal is { } d)
                    {
                        try { decimalSum += d; }
                        catch (OverflowException) { decimalOverflowed = true; }
                    }
                    else
                    {
                        decimalOverflowed = true; // a double or float: fall back to the double sum
                    }
                }

                if (numMin is null || number < numMin) { numMin = number; numMinValue = value; }
                if (numMax is null || number > numMax) { numMax = number; numMaxValue = value; }
                continue;
            }

            var date = value switch
            {
                DateTime dt => dt,
                DateTimeOffset dto => dto.DateTime,
                DateOnly dateOnly => dateOnly.ToDateTime(TimeOnly.MinValue),
                _ => (DateTime?)null
            };
            if (date is { } when)
            {
                if (dateMin is null || when < dateMin) dateMin = when;
                if (dateMax is null || when > dateMax) dateMax = when;
            }
        }

        double? sum = numericCount == 0 ? null : decimalOverflowed ? doubleSum : (double)decimalSum;

        return new SelectionStats
        {
            Count = count,
            Nulls = nulls,
            Blanks = blanks,
            Distinct = distinct.Count,
            NumericCount = numericCount,
            Sum = sum,
            Average = numericCount == 0 ? null : (decimalOverflowed ? doubleSum : (double)decimalSum) / numericCount,
            Min = numericCount > 0 ? numMinValue : dateMin,
            Max = numericCount > 0 ? numMaxValue : dateMax
        };
    }

    private static bool TryGetNumber(object value, out double number, out decimal? asDecimal)
    {
        asDecimal = null;
        switch (value)
        {
            case int i: number = i; asDecimal = i; return true;
            case long l: number = l; asDecimal = l; return true;
            case short s: number = s; asDecimal = s; return true;
            case byte b: number = b; asDecimal = b; return true;
            case sbyte sb: number = sb; asDecimal = sb; return true;
            case uint ui: number = ui; asDecimal = ui; return true;
            case ulong ul: number = ul; asDecimal = ul; return true;
            case ushort us: number = us; asDecimal = us; return true;
            case decimal m: number = (double)m; asDecimal = m; return true;
            case double d when double.IsFinite(d): number = d; return true;
            case float f when float.IsFinite(f): number = f; return true;
            case System.Numerics.BigInteger big: number = (double)big; return true;
            default: number = 0; return false;
        }
    }

    /// <summary>One line for the status bar, e.g. "Count 12 · Distinct 5 · Nulls 2 · Sum 1,234.5 · Avg 102.88 · Min 1 · Max 400".</summary>
    public string ToStatusText(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var parts = new List<string>
        {
            $"Count {Count.ToString("N0", culture)}",
            $"Distinct {Distinct.ToString("N0", culture)}",
            $"Nulls {Nulls.ToString("N0", culture)}"
        };

        if (Blanks > 0)
            parts.Add($"Blank {Blanks.ToString("N0", culture)}");

        if (Sum is { } sum)
            parts.Add($"Sum {FormatNumber(sum, culture)}");
        if (Average is { } avg)
            parts.Add($"Avg {FormatNumber(avg, culture)}");
        if (Min != null)
            parts.Add($"Min {FormatValue(Min, culture)}");
        if (Max != null)
            parts.Add($"Max {FormatValue(Max, culture)}");

        return string.Join("  ·  ", parts);
    }

    internal static string FormatNumber(double value, CultureInfo culture)
    {
        var magnitude = Math.Abs(value);
        if (magnitude != 0 && (magnitude >= 1e15 || magnitude < 1e-4))
            return value.ToString("G6", culture);
        return value.ToString("#,##0.####", culture);
    }

    private static string FormatValue(object value, CultureInfo culture) => value switch
    {
        DateTime { TimeOfDay.Ticks: 0 } date => date.ToString("yyyy-MM-dd", culture),
        DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss", culture),
        double d => FormatNumber(d, culture),
        float f => FormatNumber(f, culture),
        decimal m => FormatNumber((double)m, culture),
        IFormattable formattable => formattable.ToString("#,##0.####", culture),
        _ => value.ToString() ?? string.Empty
    };
}
