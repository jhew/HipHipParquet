using System.Data;
using System.Globalization;
using DuckDB.NET.Data;
using HipHipParquet.Controls;
using HipHipParquet.Services;
using HipHipParquet.Views;

namespace HipHipParquet.Tests;

/// <summary>
/// The view-level analyst tools: selection stats, Copy as SQL IN list, hidden-value markers,
/// fuzzy column jump, hiding empty columns, filter chips and keeping a filter as a recipe step.
/// </summary>
public class AnalystToolsTests
{
    // ── Selection stats ───────────────────────────────────────────────────

    [Fact]
    public void Stats_CountDistinctNullsAndNumbers()
    {
        var stats = SelectionStats.Compute([1, 2, 2, DBNull.Value, 5L, 2.5m]);

        Assert.Equal(6, stats.Count);
        Assert.Equal(1, stats.Nulls);
        Assert.Equal(4, stats.Distinct); // 1, 2, 5, 2.5
        Assert.Equal(5, stats.NumericCount);
        Assert.Equal(12.5, stats.Sum);
        Assert.Equal(2.5, stats.Average);
        Assert.Equal(1, stats.Min);
        Assert.Equal(5L, stats.Max);
    }

    [Fact]
    public void Stats_TextHasNoSumButCountsBlanks()
    {
        var stats = SelectionStats.Compute(["a", "a", "", "  ", null]);

        Assert.Equal(5, stats.Count);
        Assert.Equal(1, stats.Nulls);
        Assert.Equal(2, stats.Blanks);
        Assert.Equal(3, stats.Distinct); // "a", "", "  "
        Assert.Null(stats.Sum);
        Assert.Null(stats.Min);
        Assert.DoesNotContain("Sum", stats.ToStatusText(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Stats_DatesGetMinAndMax()
    {
        var stats = SelectionStats.Compute([new DateTime(2026, 3, 1), new DateTime(2025, 12, 31), DBNull.Value]);

        Assert.Equal(new DateTime(2025, 12, 31), stats.Min);
        Assert.Equal(new DateTime(2026, 3, 1), stats.Max);
        Assert.Contains("Min 2025-12-31", stats.ToStatusText(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Stats_DecimalSumIsExact()
    {
        var stats = SelectionStats.Compute([0.1m, 0.2m]);
        Assert.Equal("0.3", SelectionStats.FormatNumber(stats.Sum!.Value, CultureInfo.InvariantCulture));
    }

    // ── SQL IN list ───────────────────────────────────────────────────────

    [Fact]
    public void SqlInList_QuotesTextDedupesAndSkipsNull()
    {
        var text = CopyHelper.FormatSqlInList(["a", "O'Brien", "a", DBNull.Value, "c"], out var nulls, out var count);

        Assert.Equal("IN ('a', 'O''Brien', 'c')", text);
        Assert.Equal(1, nulls);
        Assert.Equal(3, count);
    }

    [Fact]
    public void SqlInList_NumbersAndBooleansAreBare()
    {
        var text = CopyHelper.FormatSqlInList([1, 2.5, 3m, true, new DateTime(2026, 1, 2)], out _, out _);
        Assert.Equal("IN (1, 2.5, 3, TRUE, '2026-01-02')", text);
    }

    [Fact]
    public void SqlInList_KeepsSubMillisecondTimestamps()
    {
        // 500 µs: Millisecond is 0, but the ticks are not a whole second.
        var micro = new DateTime(2024, 1, 1, 12, 0, 0).AddTicks(5000);
        var whole = new DateTime(2024, 1, 1, 12, 0, 1);
        var text = CopyHelper.FormatSqlInList([micro, whole], out _, out _);
        Assert.Equal("IN ('2024-01-01 12:00:00.0005', '2024-01-01 12:00:01')", text);
    }

    [Fact]
    public void LostZerosTooltip_HandlesDecimalWithScale()
    {
        // "1234.00" is longer than the 5 expected digits; padding by text length used to throw.
        Exception? failure = null;
        string? tooltip = null;
        var thread = new Thread(() =>
        {
            try
            {
                var cell = new CellValueText { ExpectedDigits = 5, Value = 1234.00m };
                tooltip = cell.ToolTip as string;
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Contains("01234 becomes 1234", tooltip);
    }

    [Fact]
    public void SqlInList_AllNullIsEmpty()
    {
        Assert.Equal(string.Empty, CopyHelper.FormatSqlInList([DBNull.Value, null], out var nulls, out _));
        Assert.Equal(2, nulls);
    }

    [Fact]
    public async Task SqlInList_RunsInDuckDb()
    {
        var list = CopyHelper.FormatSqlInList(["it's", "plain"], out _, out _);
        using var connection = new DuckDBConnection("DataSource=:memory:");
        await connection.OpenAsync();
        using var command = new DuckDBCommand($"SELECT count(*) FROM (VALUES ('it''s'), ('plain'), ('other')) v(x) WHERE x {list}", connection);
        Assert.Equal(2L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    // ── Hidden-value markers ──────────────────────────────────────────────

    [Theory]
    [InlineData(null, CellValueKind.Null, 0, 0)]
    [InlineData("", CellValueKind.Empty, 0, 0)]
    [InlineData("   ", CellValueKind.WhitespaceOnly, 3, 0)]
    [InlineData("\t", CellValueKind.WhitespaceOnly, 1, 0)]
    [InlineData("  abc ", CellValueKind.Padded, 2, 1)]
    [InlineData("a b", CellValueKind.Normal, 0, 0)]
    public void Markers_Classify(string? value, CellValueKind kind, int leading, int trailing)
    {
        Assert.Equal(kind, CellValueMarkers.Classify((object?)value ?? DBNull.Value, out var l, out var t));
        Assert.Equal(leading, l);
        Assert.Equal(trailing, t);
    }

    [Fact]
    public void Markers_NonTextIsNormal()
        => Assert.Equal(CellValueKind.Normal, CellValueMarkers.Classify(42, out _, out _));

    [Fact]
    public void Markers_DescribePadding()
        => Assert.Equal("2 leading spaces and 1 trailing tab", CellValueMarkers.DescribePadding("  x\t", 2, 1));

    [Fact]
    public void Markers_VisibleWhitespace()
        => Assert.Equal("··→°", CellValueText.VisibleWhitespace("  \t ", 10));

    [Fact]
    public void LostZeros_FoundInZipColumnReadAsNumbers()
    {
        object?[] zips = [90210L, 2134L, 10001L, 60601L, DBNull.Value, 1013L];

        var expected = CellValueMarkers.FindExpectedDigitCount("zip_code", zips);

        Assert.Equal(5, expected);
        Assert.True(CellValueMarkers.HasLostLeadingZeros(2134L, 5));
        Assert.False(CellValueMarkers.HasLostLeadingZeros(90210L, 5));
    }

    [Fact]
    public void LostZeros_FoundInDigitText()
        => Assert.Equal(5, CellValueMarkers.FindExpectedDigitCount("Postal", ["02134", "2134", "10001", "60601"]));

    [Fact]
    public void LostZeros_IgnoresSequentialIdsAndOtherNames()
    {
        var ids = Enumerable.Range(1, 20_000).Select(i => (object?)(long)i).ToList();
        Assert.Null(CellValueMarkers.FindExpectedDigitCount("id", ids));
        Assert.Null(CellValueMarkers.FindExpectedDigitCount("amount", [90210L, 2134L, 10001L]));
    }

    [Fact]
    public void LostZeros_IgnoresCodeColumnsThatArentDigits()
        => Assert.Null(CellValueMarkers.FindExpectedDigitCount("country_code", ["US", "GB", "FR"]));

    [Fact]
    public void LostZeros_NeedsTheLongestLengthToBeUsual()
        // Mostly 3-digit codes with a few 5-digit ones: lengths vary by design.
        => Assert.Null(CellValueMarkers.FindExpectedDigitCount("sku", [100L, 200L, 300L, 400L, 12345L]));

    [Theory]
    [InlineData("zip_code", true)]
    [InlineData("ZipCode", true)]
    [InlineData("AccountID", true)]
    [InlineData("SKUNumber", true)]
    [InlineData("zip5", true)]
    [InlineData("billing postal", true)]
    [InlineData("is_encoded", false)]
    [InlineData("barcode_type", false)]
    [InlineData("account_count", false)]
    [InlineData("zipper_size", false)]
    [InlineData("codec", false)]
    public void LostZeros_MatchesCodeWordsWhole(string name, bool expected)
        => Assert.Equal(expected, CellValueMarkers.LooksLikeCodeColumnName(name));

    [Fact]
    public void LostZeros_ReadsOnlyTheSample()
    {
        // Values past the sample are never enumerated: a throwing tail proves it.
        IEnumerable<object?> Values()
        {
            for (var i = 0; i < CellValueMarkers.ExpectedDigitSampleSize; i++)
                yield return i % 10 == 0 ? 2134L : 90210L;
            throw new InvalidOperationException("read past the sample");
        }

        Assert.Equal(5, CellValueMarkers.FindExpectedDigitCount("zip", Values()));
    }

    // ── Fuzzy column jump ─────────────────────────────────────────────────

    [Fact]
    public void Fuzzy_RanksExactThenPrefixThenSubstringThenSubsequence()
    {
        var names = new[] { "order_customer_name", "customer_name", "cust", "customer", "name" };

        var ranked = ColumnFuzzyMatcher.Rank("cust", names);

        Assert.Equal(["cust", "customer", "customer_name", "order_customer_name"], ranked);
    }

    [Fact]
    public void Fuzzy_MatchesAbbreviationsAndIgnoresSeparators()
    {
        var names = new[] { "ship_date", "customer_name", "CustomerID" };

        Assert.Equal("customer_name", ColumnFuzzyMatcher.Rank("cstnm", names).First());
        Assert.Equal("customer_name", ColumnFuzzyMatcher.Rank("customer name", names).First());
        Assert.Empty(ColumnFuzzyMatcher.Rank("zzz", names));
    }

    [Fact]
    public void Fuzzy_BlankQueryKeepsOrder()
        => Assert.Equal(["b", "a"], ColumnFuzzyMatcher.Rank("  ", ["b", "a"]));

    // ── Hide empty and single-value columns ───────────────────────────────

    [Fact]
    public void Uninformative_FindsEmptyAndSingleValueColumns()
    {
        var table = new DataTable();
        table.Columns.Add("empty", typeof(string));
        table.Columns.Add("constant", typeof(int));
        table.Columns.Add("constant_or_null", typeof(string));
        table.Columns.Add("varied", typeof(string));
        table.Rows.Add(DBNull.Value, 7, "x", "a");
        table.Rows.Add("  ", 7, DBNull.Value, "b");
        table.Rows.Add("", 7, "x", "a");

        var (empty, single) = MainWindow.FindUninformativeColumns(table, ["empty", "constant", "constant_or_null", "varied"]);

        Assert.Equal(["empty"], empty);
        Assert.Equal(["constant"], single); // "x" or NULL is two values
    }

    [Fact]
    public void Uninformative_OneRowOnlyReportsEmpty()
    {
        var table = new DataTable();
        table.Columns.Add("a", typeof(string));
        table.Columns.Add("b", typeof(string));
        table.Rows.Add("value", DBNull.Value);

        var (empty, single) = MainWindow.FindUninformativeColumns(table, ["a", "b"]);

        Assert.Equal(["b"], empty);
        Assert.Empty(single);
    }

    // ── Filter chips ──────────────────────────────────────────────────────

    private static ColumnFilterState Filter(string[] all, params string[] selected) => new()
    {
        AllValues = [.. all],
        SelectedValues = [.. selected],
        IsActive = true
    };

    [Fact]
    public void Chip_SingleValue()
    {
        var info = MainWindow.DescribeColumnFilter("status", Filter(["open", "closed", "pending"], "open"));

        Assert.Equal("status = open", info.Label);
        Assert.False(info.Exclude);
        Assert.Equal(["open"], info.Values);
    }

    [Fact]
    public void Chip_ExcludedValueReadsAsNotEqual()
    {
        var info = MainWindow.DescribeColumnFilter("status", Filter(["open", "closed", "pending", "new"], "open", "pending", "new"));

        Assert.Equal("status ≠ closed", info.Label);
        Assert.True(info.Exclude);
        Assert.Equal(["closed"], info.Values);
    }

    [Fact]
    public void Chip_BlankAndManyValues()
    {
        Assert.Equal("city is blank", MainWindow.DescribeColumnFilter("city", Filter(["(Blank)", "Oslo"], "(Blank)")).Label);

        var many = Enumerable.Range(1, 10).Select(i => $"v{i}").ToArray();
        var info = MainWindow.DescribeColumnFilter("code", Filter([.. many, "w1", "w2", "w3", "w4", "w5"], many));
        Assert.Equal("code: 10 values", info.Label);
        Assert.False(info.Exclude);
    }

    [Fact]
    public void Chip_RestoredFilterWithoutKnownValues()
    {
        // A filter restored on reload has no value list yet; it can only read as what it keeps.
        var info = MainWindow.DescribeColumnFilter("region", Filter([], "west", "east"));
        Assert.Equal("region = east, west", info.Label);
    }

    // ── Keeping a filter as a recipe step ─────────────────────────────────

    private static async Task<List<string?>> RunFilterRuleAsync(RecipeStepFactory create)
    {
        using var connection = new DuckDBConnection("DataSource=:memory:");
        await connection.OpenAsync();
        using (var setup = new DuckDBCommand(
            "CREATE TABLE t AS SELECT * FROM (VALUES ('open'), ('closed'), (NULL), (''), ('it''s'), ('  ')) v(status)", connection))
            await setup.ExecuteNonQueryAsync();

        using (var step = new DuckDBCommand(RecipeExporter.BuildStepSql(create())!, connection))
            await step.ExecuteNonQueryAsync();

        var result = new List<string?>();
        using var read = new DuckDBCommand("SELECT status FROM t ORDER BY rowid", connection);
        using var reader = await read.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
        return result;
    }

    private delegate Models.RecipeStep RecipeStepFactory();

    [Fact]
    public async Task FilterRule_KeepRunsInDuckDb()
    {
        var kept = await RunFilterRuleAsync(() => RecipeExporter.CreateFilterRule("t", "status", ["open", "it's"], includeBlank: false, exclude: false));
        Assert.Equal(["open", "it's"], kept);
    }

    [Fact]
    public async Task FilterRule_KeepWithBlankKeepsNullAndEmpty()
    {
        var kept = await RunFilterRuleAsync(() => RecipeExporter.CreateFilterRule("t", "status", ["open"], includeBlank: true, exclude: false));
        Assert.Equal(["open", null, "", "  "], kept);
    }

    [Fact]
    public async Task FilterRule_ExcludeKeepsNulls()
    {
        var kept = await RunFilterRuleAsync(() => RecipeExporter.CreateFilterRule("t", "status", ["closed"], includeBlank: false, exclude: true));
        Assert.Equal(["open", null, "", "it's", "  "], kept);
    }

    [Fact]
    public async Task FilterRule_ExcludeBlankRemovesWhitespaceOnly()
    {
        // The grid lists whitespace-only values under (blank), so excluding it removes them too.
        var kept = await RunFilterRuleAsync(() => RecipeExporter.CreateFilterRule("t", "status", ["closed"], includeBlank: true, exclude: true));
        Assert.Equal(["open", "it's"], kept);
    }

    [Fact]
    public void FilterRule_Describes()
    {
        var step = RecipeExporter.CreateFilterRule("t", "status", ["closed"], includeBlank: true, exclude: true);
        Assert.Equal("Remove rows where status is \"closed\" or blank", step.Description);
        Assert.Equal("filter", step.StepType);
    }

    // ── Transposed view skips hidden columns ──────────────────────────────

    [Fact]
    public void Transpose_LeavesOutHiddenColumns()
    {
        var table = new DataTable();
        table.Columns.Add("__RowNumber", typeof(int));
        table.Columns.Add("a", typeof(string));
        table.Columns.Add("b", typeof(string));
        table.Rows.Add(1, "x", "y");

        var result = MainWindow.BuildTransposedTable(table.DefaultView, 10, new Dictionary<string, string>(), out _, new HashSet<string> { "a" });

        Assert.Single(result.Rows.Cast<DataRow>());
        Assert.Equal("b", result.Rows[0][MainWindow.TransposedNameColumn]);
    }
}
