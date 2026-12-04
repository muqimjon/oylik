using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Oylik jadvali (asosiy oyna, sidebar bilan): standart 1280 kenglikda — Davomat ustuni ko'rinsa ham — gorizontal scroll yo'q
/// va Ism ≥ 180 px; ism bitta qatorda («…» + ToolTip). 1100 da scroll bo'lishi mumkin, Ism baribir ≥ 180.
/// </summary>
public sealed class PayrollColumnsTests : IAsyncLifetime
{
    private const string LongName = "Баходир ака";
    private static readonly TimeSpan Uz = TimeSpan.FromHours(5);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-paycols-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow? _window;
    private Employee _employee = null!;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("UZ", TimeSpan.FromHours(5), "UZ", "UZ");
    }

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, new FixedClock(new DateTimeOffset(2026, 10, 13, 10, 30, 0, Uz)));
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        _employee = await _service.CreateEmployeeAsync(LongName, 6_000_000, null, null);
        await _service.CreateEmployeeAsync("Алишер", 20_000_000, null, null);
        await _service.CreatePeriodAsync(new MonthKey(2026, 10));
    }

    public Task DisposeAsync()
    {
        _window?.Close();
        _main.Dispose();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<DataGrid> ShowAsync(int width, int height, bool attendance)
    {
        if (attendance)
        {
            await _service.AddManualEventAsync(_employee, AttendanceEventType.In, new DateTimeOffset(2026, 10, 5, 8, 0, 0, Uz), null);
            await _service.AddManualEventAsync(_employee, AttendanceEventType.Out, new DateTimeOffset(2026, 10, 5, 18, 0, 0, Uz), null);
        }
        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Payroll);
        _main.Payroll.Load();
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();
        var grid = _window.GetVisualDescendants().OfType<PayrollView>().Single().GetVisualDescendants().OfType<DataGrid>().First();
        grid.Columns.Single(c => Equals(c.Tag, "attendance")).IsVisible.Should().Be(attendance);
        return grid;
    }

    private static DataGridColumn NameColumn(DataGrid grid) => grid.Columns.Single(c => Equals(c.Header, Resources.Strings.ColName));

    [AvaloniaTheory]
    [InlineData(1536, 792, false)]
    [InlineData(1536, 792, true)]
    [InlineData(1280, 800, false)]
    [InlineData(1280, 800, true)]
    public async Task No_horizontal_scroll_and_name_at_least_180_from_1280(int width, int height, bool attendance)
    {
        var grid = await ShowAsync(width, height, attendance);
        NameColumn(grid).ActualWidth.Should().BeGreaterThanOrEqualTo(180, $"oyna {width}×{height}, davomat {attendance}");
        grid.Columns.Where(c => c.IsVisible).Sum(c => c.ActualWidth).Should().BeLessThanOrEqualTo(grid.Bounds.Width, "gorizontal scroll yo'q");
        NameShouldBeOneLine(grid);
    }

    [AvaloniaFact]
    public async Task Minimum_window_may_scroll_but_name_keeps_180()
    {
        var grid = await ShowAsync(1100, 700, attendance: true);
        NameColumn(grid).ActualWidth.Should().BeGreaterThanOrEqualTo(180);
        NameShouldBeOneLine(grid);
    }

    private static void NameShouldBeOneLine(DataGrid grid)
    {
        var name = grid.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == LongName && t.FindAncestorOfType<DataGridCell>() is not null);
        name.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.NoWrap);
        name.TextTrimming.Should().Be(Avalonia.Media.TextTrimming.CharacterEllipsis);
        ToolTip.GetTip(name.FindAncestorOfType<DataGridCell>()!).Should().Be(LongName);
        name.Bounds.Height.Should().BeLessThanOrEqualTo(grid.RowHeight, "bitta qator");
    }
}
