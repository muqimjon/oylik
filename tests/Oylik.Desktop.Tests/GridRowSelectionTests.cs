using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Contracts;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Oylik.Desktop.Services.Payslips;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Sichqoncha bilan bosish qatorni tanlaydi: Ism katagi (H12 belgisi yo'q — fon null bo'lsa hit-test qilinmas edi) va yuz
/// tugmasi (Button bosishni yutadi — dialog eski qator tanlangan holda ochilar edi). Ikkala jadval: Oylik va Xodimlar.
/// </summary>
public sealed class GridRowSelectionTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-row-select-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private readonly CancelDialogs _dialogs = new();
    private Window? _window;
    private DataGrid _grid = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths, _dialogs) { NoSync = true };
        await _main.InitializeAsync();
        await _service.CreateEmployeeAsync("Олим ака", 6_000_000, null, null);
        await _service.CreateEmployeeAsync("Санжар", 5_500_000, null, null);
        await _service.CreateEmployeeAsync("Сардор", 4_000_000, null, null);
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
        _window = new Window { Content = view, Width = 1400, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "Grid");
        _dialogs.Selected = () => _grid.SelectedItem;
    }

    private DataGridRow RowOf(object item)
    {
        Dispatcher.UIThread.RunJobs();
        return _grid.GetVisualDescendants().OfType<DataGridRow>().First(r => r.DataContext == item);
    }

    private void Click(Visual target, double? x = null)
    {
        var p = target.TranslatePoint(new Point(x ?? target.Bounds.Width / 2, target.Bounds.Height / 2), _window!)!.Value;
        _window!.MouseMove(p);
        _window!.MouseDown(p, MouseButton.Left);
        _window!.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Ism katagining matnsiz (bo'sh) joyiga bosish — fon hit-test qilinishi kerak.</summary>
    private void ClickNameCell(object item, int nameColumn)
    {
        var cell = _grid.Columns[nameColumn].GetCellContent(RowOf(item))!.FindAncestorOfType<DataGridCell>()!;
        Click(cell, cell.Bounds.Width - 20);
    }

    private void ClickFaceButton(object item)
    {
        var button = RowOf(item).GetVisualDescendants().OfType<Button>()
            .First(b => b.Command is { } c && (c == (item as PayrollRowViewModel)?.EnrollFaceCommand || c == (item as EmployeeRowViewModel)?.EnrollFaceCommand));
        Click(button);
    }

    private void EnableTerminal() => _main.Terminal.Apply([
        new TerminalStatusDto(true, "DS-1", "192.168.1.64", "DS-K1T343MX", null, DateTimeOffset.UtcNow, 0, [], "1-zavod", "0.5.0",
            DateTimeOffset.UtcNow, Guid.NewGuid())]);

    [AvaloniaFact]
    public void Payroll_click_on_name_cell_selects_the_row()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];

        ClickNameCell(rows[1], 2);
        _main.Payroll.SelectedRow.Should().Be(rows[1]);
        ClickNameCell(rows[2], 2);
        _main.Payroll.SelectedRow.Should().Be(rows[2]);
        rows[0].NameBackground.Should().NotBeNull("belgisiz katak foni Transparent — hit-test qilinadi");
    }

    [AvaloniaFact]
    public void Employees_click_on_name_cell_selects_the_row()
    {
        Show(new EmployeesView { DataContext = _main.Employees });
        var rows = _main.Employees.Rows;
        _main.Employees.SelectedRow = rows[0];

        ClickNameCell(rows[1], 1);
        _main.Employees.SelectedRow.Should().Be(rows[1]);
        ClickNameCell(rows[2], 1);
        _main.Employees.SelectedRow.Should().Be(rows[2]);
    }

    [AvaloniaFact]
    public void Payroll_face_button_selects_its_row_before_the_dialog()
    {
        EnableTerminal();
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];

        ClickFaceButton(rows[2]);

        _dialogs.SelectedAtChoose.Should().Be(rows[2], "dialog ochilganda shu qator tanlangan");
        _main.Payroll.SelectedRow.Should().Be(rows[2]);
        ((PayrollRowViewModel)_grid.SelectedItem!).Should().Be(rows[2]);
    }

    [AvaloniaFact]
    public void Employees_face_button_selects_its_row_before_the_dialog()
    {
        EnableTerminal();
        Show(new EmployeesView { DataContext = _main.Employees });
        var rows = _main.Employees.Rows;
        _main.Employees.SelectedRow = rows[0];

        ClickFaceButton(rows[2]);

        _dialogs.SelectedAtChoose.Should().Be(rows[2], "dialog ochilganda shu qator tanlangan");
        _main.Employees.SelectedRow.Should().Be(rows[2]);
        ((EmployeeRowViewModel)_grid.SelectedItem!).Should().Be(rows[2]);
    }

    [AvaloniaFact]
    public void Payroll_click_on_advance_cell_selects_its_row_before_the_advances_window()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];
        var advanceColumn = _grid.Columns.Single(c => Equals(c.Header, Strings.ColAdvance));

        var cell = advanceColumn.GetCellContent(RowOf(rows[2]))!.FindAncestorOfType<DataGridCell>()!;
        Click(cell);

        _dialogs.SelectedAtDialog.Should().Be(rows[2], "Avanslar oynasi ochilganda shu qator tanlangan");
        _main.Payroll.SelectedRow.Should().Be(rows[2]);
        ((PayrollRowViewModel)_grid.SelectedItem!).Should().Be(rows[2]);
    }

    private void RightClick(Visual target)
    {
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _window!)!.Value;
        _window!.MouseMove(p);
        _window!.MouseDown(p, MouseButton.Right);
        _window!.MouseUp(p, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Payroll_right_click_selects_the_row_and_the_payslip_menu_uses_it()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];
        var menu = _grid.ContextMenu!;

        RightClick(_grid.Columns[2].GetCellContent(RowOf(rows[2]))!.FindAncestorOfType<DataGridCell>()!);

        _main.Payroll.SelectedRow.Should().Be(rows[2]);
        ((PayrollRowViewModel)_grid.SelectedItem!).Should().Be(rows[2]);
        menu.IsOpen.Should().BeTrue();
        var item = menu.Items.OfType<MenuItem>().Single();
        item.CommandParameter.Should().Be(rows[2]);
        item.Command!.Execute(item.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        _dialogs.DialogTitle.Should().Contain(rows[2].Employee.FullName, "hisob varaqasi o'ng bosilgan xodimniki");
        menu.Close();
    }

    [AvaloniaFact]
    public void Payroll_right_click_on_the_header_does_not_open_the_row_menu()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];

        RightClick(_grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.IsEffectivelyVisible && h.Bounds.Width > 0));

        _grid.ContextMenu!.IsOpen.Should().BeFalse("qator ustida emas — qaysi xodimligi noaniq");
        _main.Payroll.SelectedRow.Should().Be(rows[0]);
    }

    [AvaloniaFact]
    public void Payroll_row_payslip_button_selects_its_row_and_opens_that_employees_payslip()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var rows = _main.Payroll.Rows;
        _main.Payroll.SelectedRow = rows[0];
        var button = RowOf(rows[2]).GetVisualDescendants().OfType<Button>().Single(b => b.Command == rows[2].ShowPayslipCommand);
        button.IsEffectivelyVisible.Should().BeTrue("terminal yoqilmagan bo'lsa ham ko'rinadi");

        Click(button);

        _dialogs.SelectedAtDialog.Should().Be(rows[2], "oyna ochilganda shu qator tanlangan");
        _dialogs.DialogTitle.Should().Contain(rows[2].Employee.FullName);
        _main.Payroll.SelectedRow.Should().Be(rows[2]);
        var preview = _dialogs.Dialog.Should().BeOfType<PayslipPreviewWindow>().Subject;
        preview.Slips.Should().ContainSingle().Which.EmployeeName.Should().Be(rows[2].Employee.FullName);
        preview.Sheet.Should().BeNull();
    }

    [AvaloniaFact]
    public void Top_sheet_button_opens_only_the_summary_sheet()
    {
        Show(new PayrollView { DataContext = _main.Payroll });
        var button = _window!.GetVisualDescendants().OfType<Button>().Single(b => b.Command == _main.Payroll.ShowSheetCommand);
        button.Content.Should().Be(Strings.SheetButton);

        Click(button);

        var preview = _dialogs.Dialog.Should().BeOfType<PayslipPreviewWindow>().Subject;
        preview.Title.Should().Be(Strings.PayrollSheet);
        preview.Slips.Should().BeEmpty("xodim varaqalari yo'q — faqat vedomost");
        preview.Sheet!.Rows.Should().HaveCount(_main.Payroll.Rows.Count);
        PayslipPdf.Images(preview.Slips, preview.Sheet, 30).Should().HaveCount(1, "bitta hujjat — vedomost");
    }

    /// <summary>Yuz dialogi — bekor; ochilgan paytdagi tanlangan qator yoziladi.</summary>
    private sealed class CancelDialogs : IDialogs
    {
        public object? SelectedAtChoose { get; private set; }
        public object? SelectedAtDialog { get; private set; }
        public string? DialogTitle { get; private set; }
        public Window? Dialog { get; private set; }
        public Func<object?>? Selected { get; set; }

        public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false) => Task.FromResult(false);
        public Task MessageAsync(string title, string message) => Task.CompletedTask;
        public Task<int> ChooseAsync(string title, string message, params string[] options)
        {
            SelectedAtChoose = Selected?.Invoke();
            return Task.FromResult(-1);
        }
        public Task<string?> PickOpenExcelAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveExcelAsync(string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task ShowDialogAsync(Window dialog)
        {
            DialogTitle = dialog.Title;
            Dialog = dialog;
            SelectedAtDialog = Selected?.Invoke();
            return Task.CompletedTask;
        }
        public Task<string[]?> PromptFieldsAsync(string title, string message, params (string Label, string Value, string? Watermark)[] fields) =>
            Task.FromResult<string[]?>(null);
        public Task<string?> PromptAsync(string title, string message, string? watermark = null) => Task.FromResult<string?>(null);
    }
}
