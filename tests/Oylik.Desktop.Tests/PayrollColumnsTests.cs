using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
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

/// <summary>
/// Oylik jadvali demo bazasida (<c>--seed docs/sample.xlsx --now 2026-10-13T10:30</c> bilan bir xil): raqamli ustunlarda hech bir
/// katak matni kesilmaydi. Headless chizishda shrift o'lchami taxminiy — shuning uchun matn kengligi haqiqiy NotoSans
/// (SkiaSharp) bilan o'lchanadi va katak kengligi/chekkalari bilan solishtiriladi.
/// </summary>
public sealed class PayrollDemoCellsTests : IAsyncLifetime
{
    private static readonly TimeSpan Uz = TimeSpan.FromHours(5);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-paydemo-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow? _window;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("UZ", TimeSpan.FromHours(5), "UZ", "UZ");
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, new FixedClock(new DateTimeOffset(2026, 10, 13, 10, 30, 0, Uz)));
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        await App.SeedDemoAsync(_main, Path.Combine(Repo(), "docs", "sample.xlsx"));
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

    // ---------- Haqiqiy shrift o'lchovi ----------

    private static readonly Dictionary<string, SkiaSharp.SKTypeface> Faces = [];

    private static SkiaSharp.SKTypeface Face(Avalonia.Media.FontWeight weight)
    {
        var file = (int)weight >= 700 ? "NotoSans-Bold.ttf" : (int)weight >= 600 ? "NotoSans-SemiBold.ttf" : "NotoSans-Regular.ttf";
        lock (Faces)
        {
            if (!Faces.TryGetValue(file, out var face))
                Faces[file] = face = SkiaSharp.SKTypeface.FromFile(Path.Combine(Repo(), "src", "Oylik.Desktop", "Assets", "Fonts", file));
            return face;
        }
    }

    private static double TextWidth(string text, double size, Avalonia.Media.FontWeight weight)
    {
        using var paint = new SkiaSharp.SKPaint { Typeface = Face(weight), TextSize = (float)size };
        return paint.MeasureText(text);
    }

    private static double Horizontal(Thickness t) => t.Left + t.Right;

    /// <summary>Elementga kerakli kenglik (haqiqiy shrift bilan): matn + chekkalar; gorizontal StackPanel — yig'indi.</summary>
    private static double Required(Visual v)
    {
        if (v is Control { IsVisible: false })
            return 0;
        var margin = v is Layoutable l ? Horizontal(l.Margin) : 0;
        switch (v)
        {
            case TextBlock tb:
                return TextWidth(tb.Text ?? "", tb.FontSize, tb.FontWeight) + margin + Horizontal(tb.Padding);
            case Control c when !double.IsNaN(c.Width):
                return c.Width + margin;
            case StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal } sp:
                var parts = sp.GetVisualChildren().Where(x => x is Control { IsVisible: true }).Select(Required).ToList();
                return parts.Sum() + sp.Spacing * Math.Max(0, parts.Count - 1) + margin;
        }
        var inner = v.GetVisualChildren().Select(Required).DefaultIfEmpty(0).Max();
        var chrome = v switch
        {
            Border b => Horizontal(b.Padding) + Horizontal(b.BorderThickness),
            ContentPresenter p => Horizontal(p.Padding) + Horizontal(p.BorderThickness),
            _ => 0,
        };
        return inner + chrome + margin;
    }

    private async Task<DataGrid> ShowAsync(int width, int height)
    {
        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Payroll);
        _main.Payroll.Load();
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();
        var grid = _window.GetVisualDescendants().OfType<PayrollView>().Single().GetVisualDescendants().OfType<DataGrid>().First();
        _main.Payroll.Rows.Should().NotBeEmpty();
        return grid;
    }

    private static IEnumerable<(DataGridColumn Column, DataGridCell Cell)> Cells(DataGrid grid) =>
        from row in grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible)
        from column in grid.Columns.Where(c => c.IsVisible)
        let cell = column.GetCellContent(row)?.FindAncestorOfType<DataGridCell>()
        where cell is not null
        select (column, cell);

    [AvaloniaTheory]
    [InlineData(1536, 792)]
    [InlineData(1280, 800)]
    public async Task Demo_numbers_are_never_clipped(int width, int height)
    {
        var grid = await ShowAsync(width, height);
        grid.Columns.Single(c => Equals(c.Tag, "attendance")).IsVisible.Should().BeTrue("demo bazada davomat bor");
        grid.Columns.Where(c => c.IsVisible).Sum(c => c.ActualWidth).Should().BeLessThanOrEqualTo(grid.Bounds.Width, "1280 da ham scroll yo'q");

        var checkedCells = 0;
        foreach (var (column, cell) in Cells(grid))
        {
            if (Equals(column.Header, Resources.Strings.ColName))
                continue; // Ism — «…» bilan qisqaradi (ToolTip'da to'liq)
            if (column.GetCellContent(cell.FindAncestorOfType<DataGridRow>()!) is not { } child)
                continue;
            var need = Required(child);
            var text = string.Join(" ", child.GetVisualDescendants().Prepend(child).OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
            need.Should().BeLessThanOrEqualTo(cell.Bounds.Width - 1, $"«{column.Header}» ustunida «{text}» sig'sin (oyna {width})");
            checkedCells++;
        }
        checkedCells.Should().BeGreaterThan(50);

        // Soatbay qatorlar: Summa = soatlik stavka (2 kasr), Kun = soat:daqiqa
        var schedule = _main.Payroll.Rows.Where(r => r.IsSchedule).ToList();
        schedule.Should().NotBeEmpty();
        schedule.Should().Contain(r => r.DailyText.Contains(','), "soatlik stavka kasr bilan");
    }

    /// <summary>Eng uzun kutilgan qiymatlar (demo'dan katta): har ustunning haqiqiy katagidagi joyga sig'ishi.</summary>
    [AvaloniaTheory]
    [InlineData(1536, 792)]
    [InlineData(1280, 800)]
    public async Task Longest_expected_values_fit(int width, int height)
    {
        var grid = await ShowAsync(width, height);
        double Room(string header)
        {
            var (_, cell) = Cells(grid).First(x => Equals(x.Column.Header, header));
            var tb = cell.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "CellTextBlock");
            return cell.Bounds.Width - 1 - Horizontal(tb.Margin);
        }
        var regular = Avalonia.Media.FontWeight.Normal;
        var bold = Avalonia.Media.FontWeight.Bold;
        TextWidth("20 000 000", 14, regular).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColSalary), "Oklad");
        TextWidth("113 636,36", 14, regular).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColDaily), "soatlik stavka (20 mln ÷ 176 soat)");
        TextWidth("1 266 667", 14, regular).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColDaily), "kunlik");
        TextWidth("143:33", 14, regular).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColDays), "soat:daqiqa");
        TextWidth("20 000 000", 14, regular).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColTotal), "Jami");
        TextWidth("−20 000 000", 14, bold).Should().BeLessThanOrEqualTo(Room(Resources.Strings.ColRemainder), "manfiy qoldiq (qalin)");

        // Avans: «qarz» belgisi + summa (shablon chekkalari bilan)
        var (_, advance) = Cells(grid).First(x => Equals(x.Column.Header, Resources.Strings.ColAdvance) && x.Cell.GetVisualDescendants().OfType<Border>().Any(b => b.Classes.Contains("debt") && b.IsVisible));
        var panel = advance.GetVisualDescendants().OfType<StackPanel>().First();
        var badge = panel.Children.OfType<Border>().First();
        var amount = panel.Children.OfType<TextBlock>().First();
        var need = Required(badge) + panel.Spacing + TextWidth("2 350 003", amount.FontSize, amount.FontWeight) + Horizontal(panel.Margin);
        need.Should().BeLessThanOrEqualTo(advance.Bounds.Width - 1, "«qarz 2 350 003»");
    }
}
