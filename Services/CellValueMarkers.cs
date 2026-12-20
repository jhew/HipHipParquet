using System.Text.RegularExpressions;

namespace HipHipParquet.Services;

/// <summary>What kind of value a grid cell holds, for values that look alike once rendered as text.</summary>
public enum CellValueKind
{
    /// <summary>An ordinary value, shown as is.</summary>
    Normal,
    /// <summary>NULL: no value at all.</summary>
    Null,
    /// <summary>An empty string: a value, but zero characters long.</summary>
    Empty,
    /// <summary>Text made only of spaces, tabs or other whitespace.</summary>
    WhitespaceOnly,
    /// <summary>Text with leading or trailing whitespace around visible characters.</summary>
    Padded
}

/// <summary>
/// Tells apart the values a grid shows the same way (NULL, empty string, whitespace-only text)
/// and finds padding and lost leading zeros, the values that pass a visual check and then break a
/// join. Display only: nothing here changes the data.
/// </summary>
public static class CellValueMarkers
{
    public static CellValueKind Classify(object? value, out int leading, out int trailing)
    {
        leading = trailing = 0;
        if (value is null or DBNull)
            return CellValueKind.Null;
        if (value is not string text)
            return CellValueKind.Normal;
        if (text.Length == 0)
            return CellValueKind.Empty;

        while (leading < text.Length && char.IsWhiteSpace(text[leading]))
            leading++;
        if (leading == text.Length)
        {
            leading = text.Length;
            return CellValueKind.WhitespaceOnly;
        }

        while (trailing < text.Length && char.IsWhiteSpace(text[text.Length - 1 - trailing]))
            trailing++;

        return leading > 0 || trailing > 0 ? CellValueKind.Padded : CellValueKind.Normal;
    }

    /// <summary>"2 leading spaces and 1 trailing tab" style description of the padding in <paramref name="text"/>.</summary>
    public static string DescribePadding(string text, int leading, int trailing)
    {
        var parts = new List<string>();
        if (leading > 0)
            parts.Add($"{leading} leading {DescribeWhitespace(text.AsSpan(0, leading), leading)}");
        if (trailing > 0)
            parts.Add($"{trailing} trailing {DescribeWhitespace(text.AsSpan(text.Length - trailing), trailing)}");
        return string.Join(" and ", parts);
    }

    public static string DescribeWhitespace(ReadOnlySpan<char> whitespace, int count)
    {
        var allSpaces = true;
        var allTabs = true;
        foreach (var ch in whitespace)
        {
            allSpaces &= ch == ' ';
            allTabs &= ch == '\t';
        }

        var noun = allSpaces ? "space" : allTabs ? "tab" : "whitespace character";
        return count == 1 ? noun : noun + "s";
    }

    // Name words for codes with a fixed number of digits, where a leading zero matters. Plain "id"
    // is left out on purpose: sequential IDs (1, 2, … 99999) have varying lengths by design.
    private static readonly HashSet<string> FixedWidthCodeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "zipcode", "postal", "postcode", "fips", "sku", "upc", "ean", "gtin", "isbn", "barcode",
        "phone", "account", "acct", "routing", "ssn", "npi", "iban", "code"
    };

    // Words that make a column a measure or a property of a code rather than the code itself:
    // account_count, barcode_type, is_postal.
    private static readonly HashSet<string> NotCodeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "count", "cnt", "total", "sum", "avg", "qty", "quantity", "amount", "amt", "balance",
        "length", "len", "type", "flag", "is", "has"
    };

    // Word boundaries in a column name: separators, lower-to-upper (zipCode), an acronym before a
    // word (SKUNumber), and letters against digits (zip5).
    private static readonly Regex NameWordSplit = new(
        @"[^A-Za-z0-9]+|(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// How many values to look at. The pattern shows well before this, and scanning every row of
    /// a million-row table on each grid rebuild would stall the UI.
    /// </summary>
    internal const int ExpectedDigitSampleSize = 10_000;

    /// <summary>
    /// True when the column name has a code word (zip, postal, sku, account, phone, …) as a whole
    /// word and nothing marking it as a measure of one. "zip_code" and "AccountID" qualify;
    /// "is_encoded", "barcode_type" and "account_count" don't.
    /// </summary>
    internal static bool LooksLikeCodeColumnName(string columnName)
    {
        var words = NameWordSplit.Split(columnName).Where(word => word.Length > 0).ToList();
        return words.Any(FixedWidthCodeWords.Contains) && !words.Any(NotCodeWords.Contains);
    }

    /// <summary>
    /// The digit count a code column's values should have, when the column looks like one that has
    /// lost leading zeros: a code-like name (zip, postal, sku, account, phone, …), digits only,
    /// most values the same length and no value longer, but some shorter. A ZIP code read as a
    /// number turns 02134 into 2134; this finds those. Null when the column doesn't fit. Only the
    /// first <see cref="ExpectedDigitSampleSize"/> values are read.
    /// </summary>
    public static int? FindExpectedDigitCount(string columnName, IEnumerable<object?> values)
    {
        if (!LooksLikeCodeColumnName(columnName))
            return null;

        var lengths = new Dictionary<int, int>();
        var total = 0;
        foreach (var value in values.Take(ExpectedDigitSampleSize))
        {
            var digits = GetDigitCount(value);
            if (digits == null)
            {
                if (value is null or DBNull || value is string s && s.Length == 0)
                    continue;
                return null; // a value that isn't a non-negative whole number: not a digit code
            }

            lengths[digits.Value] = lengths.GetValueOrDefault(digits.Value) + 1;
            total++;
        }

        if (total < 2 || lengths.Count < 2)
            return null;

        var longest = lengths.Keys.Max();
        if (longest < 3 || lengths[longest] * 2 < total)
            return null; // the longest length must also be the usual one

        return longest;
    }

    /// <summary>True when <paramref name="value"/> is a digit code shorter than <paramref name="expectedDigits"/>.</summary>
    public static bool HasLostLeadingZeros(object? value, int expectedDigits)
        => GetDigitCount(value) is { } digits && digits < expectedDigits;

    /// <summary>Number of digits in a non-negative whole number or a digits-only string; otherwise null.</summary>
    internal static int? GetDigitCount(object? value)
    {
        switch (value)
        {
            case int or long or short or byte or sbyte or uint or ulong or ushort:
            {
                var number = Convert.ToDecimal(value);
                return number < 0 ? null : number.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            }
            case decimal m when m >= 0 && m == decimal.Truncate(m):
                return decimal.Truncate(m).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            case string text when text.Length > 0 && text.All(char.IsAsciiDigit):
                return text.Length;
            default:
                return null;
        }
    }
}
