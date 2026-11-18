using System.Text.Json;
using System.IO;
using System.Windows.Controls;
using GXBRIEL.VPN.App.Services;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class PreferencesTests
{
    [Fact]
    public void PartialLayoutKeepsSavedAbsoluteIndexAndUnsavedColumnOrder() => WpfHost.Run(() =>
    {
        var grid = CreateGrid();
        var prefs = new UserPreferences();
        prefs.ColumnLayouts["C"] = new() { DisplayIndex = 2, Width = 92 };
        UserPreferencesManager.RestoreDataGridLayout(grid, prefs);
        Assert.Equal(new[] { "A", "B", "C", "D" }, Order(grid));
        Assert.Equal(92, grid.Columns[2].Width.Value);
    });

    [Fact]
    public void FullLayoutRestoresPermutation() => WpfHost.Run(() =>
    {
        var grid = CreateGrid();
        var prefs = new UserPreferences();
        foreach (var (key, index) in new[] { ("D", 0), ("B", 1), ("A", 2), ("C", 3) })
            prefs.ColumnLayouts[key] = new() { DisplayIndex = index };
        UserPreferencesManager.RestoreDataGridLayout(grid, prefs);
        Assert.Equal(new[] { "D", "B", "A", "C" }, Order(grid));
    });

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidWidthsDoNotPreventOrderRestoration(double width) => WpfHost.Run(() =>
    {
        var grid = CreateGrid();
        var prefs = new UserPreferences();
        prefs.ColumnLayouts["C"] = new() { DisplayIndex = 0, Width = width };
        UserPreferencesManager.RestoreDataGridLayout(grid, prefs);
        Assert.Equal("C", Order(grid)[0]);
        Assert.Equal(80, grid.Columns[2].Width.Value);
    });

    [Fact]
    public void AtomicSaveReplacesCompleteDocumentAndPreservesPreviousOnSerializationFailure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gx-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "preferences.json");
            UserPreferencesManager.SaveToFile(path, new() { MixedConcurrency = 3 });
            UserPreferencesManager.SaveToFile(path, new() { MixedConcurrency = 12 });
            Assert.Equal(12, JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path))!.MixedConcurrency);
            Assert.Single(Directory.GetFiles(directory));
            var invalid = new UserPreferences();
            invalid.ColumnLayouts["C"] = new() { Width = double.NaN };
            Assert.Throws<ArgumentException>(() => UserPreferencesManager.SaveToFile(path, invalid));
            Assert.Equal(12, JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(path))!.MixedConcurrency);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static DataGrid CreateGrid()
    {
        var grid = new DataGrid();
        foreach (var name in new[] { "A", "B", "C", "D" }) grid.Columns.Add(new DataGridTextColumn { Header = name, Width = 80 });
        return grid;
    }

    private static string[] Order(DataGrid grid) => grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => (string)c.Header).ToArray();
}
