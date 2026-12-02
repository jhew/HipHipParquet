using System.Data;
using HipHipParquet.Views;
using Xunit;

namespace HipHipParquet.Tests
{
    public class TransposeTests
    {
        private static DataTable CreateTable()
        {
            var dt = new DataTable();
            dt.Columns.Add("__RowNumber", typeof(long));
            dt.Columns.Add("Name", typeof(string));
            dt.Columns.Add("Age", typeof(int));
            dt.Columns.Add("Blob", typeof(byte[]));
            dt.Rows.Add(1L, "Ann", 30, new byte[] { 0x0A, 0xFF });
            dt.Rows.Add(2L, "Bob", DBNull.Value, DBNull.Value);
            dt.Rows.Add(3L, "Cy", 41, DBNull.Value);
            return dt;
        }

        [Fact]
        public void ColumnsBecomeRowsAndRecordsBecomeColumns()
        {
            var view = CreateTable().DefaultView;
            var types = new Dictionary<string, string> { ["Age"] = "INTEGER" };

            var result = MainWindow.BuildTransposedTable(view, 100, types, out var labels);

            Assert.Equal(new[] { "#1", "#2", "#3" }, labels);
            Assert.Equal(3, result.Rows.Count); // __RowNumber is not a row
            Assert.Equal("Name", result.Rows[0][MainWindow.TransposedNameColumn]);
            Assert.Equal("Bob", result.Rows[0][MainWindow.TransposedRecordColumn(1)]);
            Assert.Equal("INTEGER", result.Rows[1][MainWindow.TransposedTypeColumn]);
            Assert.Equal("String", result.Rows[0][MainWindow.TransposedTypeColumn]);
            Assert.Equal(string.Empty, result.Rows[1][MainWindow.TransposedRecordColumn(1)]);
            Assert.StartsWith("0x0AFF", (string)result.Rows[2][MainWindow.TransposedRecordColumn(0)]);
        }

        [Theory]
        [InlineData(0, MainWindow.MaxTransposedRecords)]
        [InlineData(10, MainWindow.MaxTransposedRecords)]
        [InlineData(2_000, 100)]
        [InlineData(1_000_000, 1)]
        public void RecordLimitKeepsCellCountWithinBudget(int columns, int expected)
        {
            var limit = MainWindow.TransposedRecordLimit(columns);

            Assert.Equal(expected, limit);
            Assert.True(columns == 0 || limit == 1 || (long)limit * columns <= MainWindow.MaxTransposedCells);
        }

        [Fact]
        public void FollowsFilterAndSortAndCapsRecords()
        {
            var view = CreateTable().DefaultView;
            view.RowFilter = "Name <> 'Bob'";
            view.Sort = "Name DESC";

            var result = MainWindow.BuildTransposedTable(view, 1, new Dictionary<string, string>(), out var labels);

            Assert.Equal(new[] { "#3" }, labels);
            Assert.Equal(3, result.Columns.Count); // name, type, one record
            Assert.Equal("Cy", result.Rows[0][MainWindow.TransposedRecordColumn(0)]);
        }
    }
}
