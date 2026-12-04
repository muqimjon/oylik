using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Data;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Xodimlar jadvali (asosiy oyna, sidebar bilan): Ism ustuni tor bo'lib qolmaydi (≥ 200 px), ism bitta qatorda («…» + ToolTip),
/// qolgan ustunlar keng ekranda bo'sh joyni yemaydi. Ustun chegarasini sudrab kengaytirish ishlaydi.
/// </summary>
public sealed class EmployeesColumnsTests : IAsyncLifetime
{
    private const string LongName = "Баходир ака";
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-empcols-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow? _window;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        await _service.CreateEmployeeAsync(LongName, 6_000_000, null, null);
        await _service.CreateEmployeeAsync("Алишер", 5_500_000, null, null);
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

    private DataGrid Show(int width, int height)
    {
        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Employees);
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();
        return _window.GetVisualDescendants().OfType<EmployeesView>().Single().GetVisualDescendants().OfType<DataGrid>().First();
    }

    private static DataGridColumn NameColumn(DataGrid grid) => grid.Columns.Single(c => Equals(c.Tag, "sort-name"));

    [AvaloniaTheory]
    [InlineData(1536, 792)]
    [InlineData(1280, 800)]
    [InlineData(1100, 700)]
    public void Name_column_is_at_least_200_px_and_names_stay_on_one_line(int width, int height)
    {
        var grid = Show(width, height);
        NameColumn(grid).ActualWidth.Should().BeGreaterThanOrEqualTo(200, $"oyna {width}×{height}");

        var name = grid.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == LongName && t.FindAncestorOfType<DataGridCell>() is not null);
        name.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.NoWrap);
        name.TextTrimming.Should().Be(Avalonia.Media.TextTrimming.CharacterEllipsis);
        var cell = name.FindAncestorOfType<DataGridCell>()!;
        ToolTip.GetTip(cell).Should().Be(LongName, "to'liq ism ToolTip'da");
        name.Bounds.Height.Should().BeLessThanOrEqualTo(grid.RowHeight, "bitta qator");
        name.Bounds.Width.Should().BeLessThanOrEqualTo(NameColumn(grid).ActualWidth);
    }

    [AvaloniaFact]
    public void Wide_screen_gives_spare_space_to_the_name_not_to_fixed_columns()
    {
        var grid = Show(1536, 792);
        var nameWidth = NameColumn(grid).ActualWidth;
        var note = grid.Columns.Single(c => c.Header as string == Oylik.Desktop.Resources.Strings.Note);
        nameWidth.Should().BeGreaterThan(note.ActualWidth, "Ism 2*, Izoh *");
        grid.Columns.Where(c => c.IsVisible).Sum(c => c.ActualWidth).Should().BeLessThanOrEqualTo(grid.Bounds.Width + 1, "1536 da gorizontal scroll yo'q");
    }

    /// <remarks>
    /// Yulduzli ustunlar (Ism 2*, Izoh *, Jadval 1.2*) DataGrid'da faqat o'ngidagi yulduzli ustunlar hisobiga kengayadi;
    /// 1536 da ular MinWidth'ga yaqin — sudrash deyarli ta'sir qilmaydi (avvalgi tartibda Ism yagona yulduz edi — umuman kengaymasdi).
    /// Qat'iy ustunlar sudraladi; Ism MinWidth'dan torayib ketmaydi.
    /// </remarks>
    [AvaloniaTheory]
    [InlineData(0, 40, 40)]    // Tabel (qat'iy): +40
    [InlineData(0, -30, -30)]  // Tabel: -30
    [InlineData(4, 30, 30)]    // Oklad (qat'iy)
    public void Dragging_a_header_edge_resizes_the_column(int index, int delta, int expected)
    {
        var grid = Show(1536, 792);
        var window = _window!;
        grid.CanUserResizeColumns.Should().BeTrue();
        var column = grid.Columns[index];
        var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, column.Header));
        var before = column.ActualWidth;
        var edge = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(edge);
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge + new Point(delta, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(edge + new Point(delta, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        column.ActualWidth.Should().BeApproximately(before + expected, 2, "sarlavha chegarasini sudrash ustun kengligini o'zgartiradi");
    }

    [AvaloniaFact]
    public void Name_cannot_be_dragged_below_200()
    {
        var grid = Show(1536, 792);
        var window = _window!;
        var column = NameColumn(grid);
        var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, column.Header));
        var edge = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(edge);
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge - new Point(120, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(edge - new Point(120, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        column.ActualWidth.Should().BeGreaterThanOrEqualTo(200);
    }
}
