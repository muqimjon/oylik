using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Katak tahrirda (matn terilgan, Enter hali bosilmagan) turganda qator yangilanishi (sinxron, terminal nudge'i, til,
/// boshqa qator saqlanishi) terilgan matnni eski qiymat bilan bosib ketmasligi kerak — Enter'dan keyin terilgani saqlanadi.
/// Ikkala jadval: Xodimlar (ism, izoh) va Oylik (ism, summa).
/// </summary>
public sealed class GridRefreshDuringEditTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-grid-refresh-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private Window? _window;
    private DataGrid _grid = null!;
    private Employee _olim = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        _olim = await _service.CreateEmployeeAsync("Олим ака", 6_000_000, null, null);
        await _service.CreatePeriodAsync(new MonthKey(2026, 10));
        _main.RefreshBranchOptions();
        _main.Employees.Load();
        _main.Payroll.Load();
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

    private void Show(UserControl view)
    {
        _window = new Window { Content = view, Width = 1280, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "Grid");
    }

    private void ShowEmployees() => Show(new EmployeesView { DataContext = _main.Employees });

    private void ShowPayroll() => Show(new PayrollView { DataContext = _main.Payroll });

    private static async Task PumpAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private TextBox? EditingBox()
    {
        Dispatcher.UIThread.RunJobs();
        return _grid.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(t => t.IsEffectivelyVisible && t.FindAncestorOfType<DataGridCell>() is not null);
    }

    /// <summary>MainWindowViewModel.OnSynced'dagi va boshqa hamma qator yangilanishlari (ikkala jadval).</summary>
    private void RefreshEverything()
    {
        _main.Employees.RefreshFaces();
        _main.Employees.RefreshTexts();
        foreach (var row in _main.Employees.Rows)
            row.Refresh(); // Save()/Reject — boshqa (yoki shu) qator
        _main.Payroll.RefreshTotals();
        _main.Payroll.RefreshFaces();
        _main.Payroll.RefreshTexts();
    }

    private async Task TypeIntoCellAsync(object row, int column, string text)
    {
        _grid.SelectedItem = row;
        _grid.CurrentColumn = _grid.Columns[column];
        _grid.Focus();
        Dispatcher.UIThread.RunJobs();
        _window!.KeyTextInput(text);
        await PumpAsync();
        EditingBox()!.Text.Should().Be(text);
    }

    private async Task RefreshThenEnterAsync(string typed)
    {
        RefreshEverything();
        await PumpAsync();
        EditingBox()!.Text.Should().Be(typed, "tahrirdagi matn yangilanishda saqlanadi");
        _window!.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await PumpAsync();
    }

    /// <summary>Katakda ko'rinayotgan matn.</summary>
    private string Shown(Guid id, int columnIndex)
    {
        Dispatcher.UIThread.RunJobs();
        var column = _grid.Columns[columnIndex];
        var row = _grid.GetVisualDescendants().OfType<DataGridRow>()
            .First(r => (r.DataContext as EmployeeRowViewModel)?.Employee.Id == id || (r.DataContext as PayrollRowViewModel)?.Employee.Id == id);
        return column.GetCellContent(row) is TextBlock t ? t.Text ?? "" : "<none>";
    }

    [AvaloniaFact]
    public async Task Employees_new_employee_name_survives_refresh_during_edit()
    {
        ShowEmployees();
        await _main.Employees.NewEmployeeCommand.ExecuteAsync(null);
        await PumpAsync();
        var created = _service.Employees.Single(e => e.FullName == "Yangi xodim");
        EditingBox().Should().NotBeNull("yangi xodim ismi tahrirga ochiladi");
        _window!.KeyTextInput("Ali");
        await PumpAsync();

        await RefreshThenEnterAsync("Ali");

        created.FullName.Should().Be("Ali");
        Shown(created.Id, 1).Should().Be("Ali");
    }

    [AvaloniaFact]
    public async Task Employees_name_and_note_survive_refresh_during_edit()
    {
        ShowEmployees();
        await TypeIntoCellAsync(_main.Employees.Rows.Single(r => r.Employee == _olim), 1, "Санжар");
        await RefreshThenEnterAsync("Санжар");
        _olim.FullName.Should().Be("Санжар");

        await TypeIntoCellAsync(_main.Employees.Rows.Single(r => r.Employee == _olim), 3, "smena 2");
        await RefreshThenEnterAsync("smena 2");
        _olim.Note.Should().Be("smena 2");
        Shown(_olim.Id, 1).Should().Be("Санжар");
        Shown(_olim.Id, 3).Should().Be("smena 2");
    }

    [AvaloniaFact]
    public async Task Payroll_name_and_salary_survive_refresh_during_edit()
    {
        ShowPayroll();
        var line = _main.Payroll.Period!.Lines.Single(l => l.EmployeeId == _olim.Id);

        await TypeIntoCellAsync(_main.Payroll.Rows.Single(r => r.Employee == _olim), 2, "Сардор");
        await RefreshThenEnterAsync("Сардор");
        _olim.FullName.Should().Be("Сардор");

        await TypeIntoCellAsync(_main.Payroll.Rows.Single(r => r.Employee == _olim), 1, "7500000");
        await RefreshThenEnterAsync("7500000");
        line.MonthlySalary.Should().Be(7_500_000);
        Shown(_olim.Id, 2).Should().Be("Сардор");
        Shown(_olim.Id, 1).Should().Be(NumberText.Money(7_500_000));
    }

    [AvaloniaFact]
    public async Task Refresh_during_edit_is_applied_after_the_edit_ends()
    {
        ShowEmployees();
        var row = _main.Employees.Rows.Single(r => r.Employee == _olim);
        await TypeIntoCellAsync(row, 1, "Нодир");
        row.IsEditing.Should().BeTrue();
        _olim.Note = "tashqaridan"; // masalan, sinxron boshqa zavoddan olib keldi
        RefreshEverything();
        await PumpAsync();

        _window!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await PumpAsync();
        row.IsEditing.Should().BeFalse();
        _olim.FullName.Should().Be("Олим ака", "Esc — bekor");
        Shown(_olim.Id, 3).Should().Be("tashqaridan", "kechiktirilgan yangilanish tahrirdan keyin");
    }

    [AvaloniaFact]
    public async Task Ctrl_N_in_employees_commits_the_open_edit_then_adds_a_new_employee()
    {
        ShowEmployees();
        await TypeIntoCellAsync(_main.Employees.Rows.Single(r => r.Employee == _olim), 1, "Санжар");

        _window!.KeyPress(Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
        await PumpAsync();

        _olim.FullName.Should().Be("Санжар", "ochiq tahrir avval saqlanadi");
        var created = _service.Employees.Single(e => e.FullName == "Yangi xodim");
        EditingBox().Should().NotBeNull("yangi xodim ismi tahrirga ochiladi");
        _window!.KeyTextInput("Ali");
        await PumpAsync();
        _window!.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await PumpAsync();
        created.FullName.Should().Be("Ali");
    }
}
