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
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>5.4 Xodimlar: ✕ va Delete — tarixsiz xodim tasdiqdan keyin o'chadi; tarixlida ✕ yo'q, Delete xabar beradi.</summary>
public sealed class EmployeeDeleteUiTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-delete-ui-" + Guid.NewGuid().ToString("N"));
    private readonly ConfirmDialogs _dialogs = new();
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private Window _window = null!;
    private DataGrid _grid = null!;
    private PayrollPeriod _oct = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths, _dialogs) { NoSync = true };
        await _main.InitializeAsync();
        _oct = await _service.CreatePeriodAsync(new MonthKey(2026, 10));
        await _service.CreateEmployeeInRosterAsync("Нодир", 5_000_000, null, null);
        await _service.CreateEmployeeInRosterAsync("Олим ака", 6_000_000, null, null);
        var sanjar = await _service.CreateEmployeeInRosterAsync("Санжар", 5_500_000, null, null);
        await _service.SetDaysWorkedAsync(_oct, _oct.FindLine(sanjar.Id)!, 5); // tarixli
        _main.RefreshBranchOptions();
        _main.Employees.Load();
        _main.Payroll.Load();

        var view = new EmployeesView { DataContext = _main.Employees };
        _window = new Window { Content = view, Width = 1400, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "Grid");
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

    private static async Task PumpAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private EmployeeRowViewModel Row(string name) => _main.Employees.Rows.Single(r => r.Employee.FullName == name);

    private Button? DeleteButton(EmployeeRowViewModel row)
    {
        Dispatcher.UIThread.RunJobs();
        return _grid.GetVisualDescendants().OfType<DataGridRow>().First(r => r.DataContext == row)
            .GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Command == row.DeleteCommand && b.IsEffectivelyVisible);
    }

    private void Click(Visual target)
    {
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void PressDelete(EmployeeRowViewModel row)
    {
        _grid.SelectedItem = row;
        _grid.CurrentColumn = _grid.Columns[0];
        _grid.Focus();
        Dispatcher.UIThread.RunJobs();
        _window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
    }

    [AvaloniaFact]
    public async Task Cross_button_deletes_an_employee_without_history_after_confirmation()
    {
        var olim = Row("Олим ака");
        var button = DeleteButton(olim);
        button.Should().NotBeNull("bo'sh ochiq oy qatori — tarix emas, ✕ ko'rinadi");

        _dialogs.Confirm = false;
        Click(button!);
        await PumpAsync();
        _main.Employees.Rows.Should().Contain(r => r.Employee.FullName == "Олим ака", "tasdiqlanmadi");

        _dialogs.Confirm = true;
        Click(DeleteButton(Row("Олим ака"))!);
        await PumpAsync();
        _main.Employees.Rows.Select(r => r.Employee.FullName).Should().NotContain("Олим ака");
        _service.Employees.Should().NotContain(e => e.FullName == "Олим ака");
        _oct.Lines.Should().NotContain(l => l.EmployeeId == olim.Employee.Id, "ochiq oydagi bo'sh qatori ham o'chdi");
        _main.Payroll.Rows.Should().NotContain(r => r.Employee.Id == olim.Employee.Id);
        _dialogs.Confirms.Should().Be(2);
    }

    [AvaloniaFact]
    public async Task Delete_key_deletes_the_selected_employee_without_history()
    {
        PressDelete(Row("Нодир"));
        await PumpAsync();
        _service.Employees.Should().NotContain(e => e.FullName == "Нодир");
        _main.Employees.Rows.Select(r => r.Employee.FullName).Should().NotContain("Нодир");
        _main.Employees.SelectedRow.Should().NotBeNull("qo'shni qator tanlanadi");
    }

    [AvaloniaFact]
    public async Task Employee_with_history_has_no_cross_and_delete_key_shows_the_message()
    {
        var sanjar = Row("Санжар");
        DeleteButton(sanjar).Should().BeNull("tarixli — faqat nofaol");

        PressDelete(sanjar);
        await PumpAsync();

        _main.StatusError.Should().Be(Strings.DeleteBlocked);
        _dialogs.Confirms.Should().Be(0, "tasdiq so'ralmaydi");
        _service.Employees.Should().Contain(sanjar.Employee);
    }

    [AvaloniaFact]
    public async Task Delete_key_inside_an_open_cell_edit_does_not_delete()
    {
        var nodir = Row("Нодир");
        _grid.SelectedItem = nodir;
        _grid.CurrentColumn = _grid.Columns[1];
        _grid.Focus();
        Dispatcher.UIThread.RunJobs();
        _window.KeyTextInput("Ab");
        await PumpAsync();
        _window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        await PumpAsync();
        _dialogs.Confirms.Should().Be(0);
        _service.Employees.Should().Contain(nodir.Employee);
    }

    private sealed class ConfirmDialogs : IDialogs
    {
        public bool Confirm { get; set; } = true;
        public int Confirms { get; private set; }

        public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false)
        {
            Confirms++;
            return Task.FromResult(Confirm);
        }
        public Task MessageAsync(string title, string message) => Task.CompletedTask;
        public Task<int> ChooseAsync(string title, string message, params string[] options) => Task.FromResult(-1);
        public Task<string?> PickOpenExcelAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveExcelAsync(string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task ShowDialogAsync(Window dialog) => Task.CompletedTask;
        public Task<string[]?> PromptFieldsAsync(string title, string message, params (string Label, string Value, string? Watermark)[] fields) =>
            Task.FromResult<string[]?>(null);
        public Task<string?> PromptAsync(string title, string message, string? watermark = null) => Task.FromResult<string?>(null);
    }
}
