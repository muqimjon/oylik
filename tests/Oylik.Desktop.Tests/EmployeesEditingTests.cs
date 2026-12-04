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
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>5.4 Xodimlar — Excel kabi jadvalda tahrir; R9 (ochiq oy qatori ham); tarmoq va filtr (3.9).</summary>
public sealed class EmployeesEditingTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-employees-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private Window _window = null!;
    private DataGrid _grid = null!;
    private Employee _olim = null!;
    private PayrollPeriod _oct = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        _olim = await _service.CreateEmployeeAsync("Олим ака", 6_000_000, null, null, Branch.DefaultFirstId);
        await _service.CreateEmployeeAsync("Гайрат", 5_500_000, null, null, Branch.DefaultSecondId);
        await _service.CreateEmployeeAsync("Жамшид", 4_000_000, null, null);
        _oct = await _service.CreatePeriodAsync(new MonthKey(2026, 10));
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

    private void Show()
    {
        var view = new EmployeesView { DataContext = _main.Employees };
        _window = new Window { Content = view, Width = 1280, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "Grid");
    }

    private EmployeeRowViewModel Row(string name) => _main.Employees.Rows.Single(r => r.Employee.FullName == name);

    private void SelectCell(EmployeeRowViewModel row, int column)
    {
        _grid.SelectedItem = row;
        _grid.CurrentColumn = _grid.Columns[column];
        _grid.Focus();
        Dispatcher.UIThread.RunJobs();
    }

    private TextBox EditingBox()
    {
        Dispatcher.UIThread.RunJobs();
        return _grid.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible && t.FindAncestorOfType<DataGridCell>() is not null);
    }

    [AvaloniaTheory]
    [InlineData(1)] // Ism
    [InlineData(3)] // Izoh (bo'sh emas bo'lsin)
    [InlineData(4)] // Oklad
    [InlineData(5)] // Kunlik
    public void F2_selects_all_like_payroll(int column)
    {
        _olim.Note = "Sex";
        Show();
        SelectCell(Row("Олим ака"), column);
        _window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        var box = EditingBox();
        box.SelectedText.Should().Be(box.Text);
        box.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.NoWrap);
    }

    [AvaloniaFact]
    public void Typing_salary_updates_card_and_open_month_line_r9_r11()
    {
        Show();
        SelectCell(Row("Олим ака"), 4);
        _window.KeyTextInput("9");
        EditingBox().Text.Should().Be("9");
        _olim.MonthlySalary.Should().Be(6_000_000, "Enter'gacha saqlanmaydi");
        _window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();

        _olim.MonthlySalary.Should().Be(9_000_000);
        _olim.DailyRate.Should().Be(300_000);
        _oct.FindLine(_olim.Id)!.MonthlySalary.Should().Be(9_000_000);
        _oct.FindLine(_olim.Id)!.DailyRate.Should().Be(300_000);
    }

    [AvaloniaFact]
    public void Manual_daily_is_blue_italic_and_escape_cancels()
    {
        Show();
        var row = Row("Гайрат");
        SelectCell(row, 5);
        _window.KeyTextInput("1");
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        row.IsManualDaily.Should().BeFalse();

        _window.KeyTextInput("190");
        _window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        row.IsManualDaily.Should().BeTrue();
        row.DailyFontStyle.Should().Be(Avalonia.Media.FontStyle.Italic);
        _oct.FindLine(row.Employee.Id)!.DailyRate.Should().Be(row.Employee.DailyRate);

        row.ResetDailyCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        row.IsManualDaily.Should().BeFalse();
    }

    [AvaloniaFact]
    public void Changing_branch_in_the_grid_moves_open_line_and_filter_follows()
    {
        Show();
        var row = Row("Жамшид");
        row.Branch.Should().BeSameAs(row.BranchChoices[0], "belgilanmagan");
        row.Branch = row.BranchChoices.Single(c => c.Filter.BranchId == Branch.DefaultSecondId);
        Dispatcher.UIThread.RunJobs();

        row.Employee.BranchId.Should().Be(Branch.DefaultSecondId);
        _oct.FindLine(row.Employee.Id)!.BranchId.Should().Be(Branch.DefaultSecondId);
        _main.BranchOptions.Should().NotContain(o => o.Filter.IsUnassigned, "belgilanmagan xodim qolmadi");

        _main.SelectedBranchOption = _main.BranchOptions.Single(o => o.Filter.BranchId == Branch.DefaultSecondId);
        Dispatcher.UIThread.RunJobs();
        _main.Employees.Rows.Select(r => r.Employee.FullName).Should().BeEquivalentTo("Гайрат", "Жамшид");
        _main.Payroll.Rows.Select(r => r.Employee.FullName).Should().BeEquivalentTo("Гайрат", "Жамшид");
        _main.Payroll.SumCount.Should().Be("2");
        _service.Settings.BranchFilter.Should().Be(Branch.DefaultSecondId.ToString(), "filtr eslab qolinadi");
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

    [AvaloniaFact]
    public async Task Unchecking_active_removes_the_row_at_once_and_selects_its_neighbour()
    {
        Show();
        var vm = _main.Employees;
        vm.Rows.Select(r => r.Employee.FullName).Should().Equal("Гайрат", "Жамшид", "Олим ака");
        var counts = (vm.CountActive, vm.CountInactive);
        vm.SelectedRow = Row("Жамшид");

        Row("Жамшид").IsActive = false;
        await PumpAsync();

        vm.Rows.Select(r => r.Employee.FullName).Should().Equal("Гайрат", "Олим ака");
        vm.SelectedRow!.Employee.FullName.Should().Be("Олим ака", "keyingi qator");
        vm.CountActive.Should().EndWith("· 2").And.NotBe(counts.CountActive);
        vm.CountInactive.Should().EndWith("· 1");

        vm.SelectedRow = Row("Олим ака");
        Row("Олим ака").IsActive = false; // oxirgi qator — oldingisi tanlanadi
        await PumpAsync();
        vm.Rows.Select(r => r.Employee.FullName).Should().Equal("Гайрат");
        vm.SelectedRow!.Employee.FullName.Should().Be("Гайрат");
        vm.CountInactive.Should().EndWith("· 2");
    }

    [AvaloniaFact]
    public async Task Checking_active_in_inactive_filter_removes_the_row_and_in_all_filter_it_stays()
    {
        await _service.SetEmployeeActiveAsync(_olim, false);
        Show();
        var vm = _main.Employees;
        vm.Filter = EmployeeFilter.Inactive;
        vm.Rows.Select(r => r.Employee.FullName).Should().Equal("Олим ака");

        Row("Олим ака").IsActive = true;
        await PumpAsync();
        _olim.IsActive.Should().BeTrue();
        vm.Rows.Should().BeEmpty();
        vm.CountInactive.Should().EndWith("· 0");

        vm.Filter = EmployeeFilter.All;
        var row = Row("Олим ака");
        vm.SelectedRow = row;
        row.IsActive = false;
        await PumpAsync();
        _olim.IsActive.Should().BeFalse();
        vm.Rows.Should().Contain(row, "«Hammasi»da qator joyida qoladi (qayta qurilmaydi)");
        vm.SelectedRow.Should().Be(row);
        vm.CountInactive.Should().EndWith("· 1");
    }

    private void ClickHeader(string text)
    {
        Dispatcher.UIThread.RunJobs();
        var header = _grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, text));
        var p = header.TranslatePoint(new Avalonia.Point(header.Bounds.Width / 2, header.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private IEnumerable<string> Names => _main.Employees.Rows.Select(r => r.Employee.FullName);

    [AvaloniaFact]
    public void Clicking_tabel_and_name_headers_sorts_and_the_order_survives_load()
    {
        Show();
        var vm = _main.Employees;
        Names.Should().Equal("Гайрат", "Жамшид", "Олим ака"); // standart — ism bo'yicha
        var byTabel = vm.Rows.OrderBy(r => r.TabelNo).Select(r => r.Employee.FullName).ToList();

        ClickHeader(vm.TabelHeader);
        vm.Sort.Should().Be(EmployeeSort.Tabel);
        Names.Should().Equal(byTabel);
        vm.TabelHeader.Should().EndWith("▲");

        ClickHeader(vm.TabelHeader);
        Names.Should().Equal(Enumerable.Reverse(byTabel));
        vm.TabelHeader.Should().EndWith("▼");

        vm.Load(); // filtr / qidiruv / saqlashdan keyingi qayta qurish
        Names.Should().Equal(Enumerable.Reverse(byTabel), "tartib saqlanadi");
        vm.SearchText = "а";
        vm.Rows.Select(r => r.TabelNo).Should().BeInDescendingOrder("qidiruvdan keyin ham");

        vm.SearchText = "";
        ClickHeader(vm.NameHeader);
        Names.Should().Equal("Гайрат", "Жамшид", "Олим ака");
        vm.TabelHeader.Should().NotContain("▲").And.NotContain("▼");
        ClickHeader(vm.NameHeader);
        Names.Should().Equal("Олим ака", "Жамшид", "Гайрат");

        ClickHeader(Strings.Note); // boshqa ustunlar tartiblanmaydi
        Names.Should().Equal("Олим ака", "Жамшид", "Гайрат");
    }

    [AvaloniaFact]
    public void New_employee_gets_filter_branch_and_name_cell_opens_for_editing()
    {
        _main.SelectedBranchOption = _main.BranchOptions.Single(o => o.Filter.BranchId == Branch.DefaultFirstId);
        Show();
        _main.Employees.NewEmployeeCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var created = _service.Employees.Single(e => e.FullName == "Yangi xodim");
        created.BranchId.Should().Be(Branch.DefaultFirstId);
        var box = EditingBox();
        box.Text.Should().Be("Yangi xodim");
        box.SelectedText.Should().Be("Yangi xodim");
    }

    private EmployeeRowViewModel EditingRow => _main.Employees.Rows.Single(r => r.IsEditing);

    /// <summary>Ctrl+N ketma-ket: kechiktirilgan tahrir so'rovlari eskiradi (Rows har safar qayta quriladi) — istisno yo'q, oxirgisi ochiladi.</summary>
    [AvaloniaFact]
    public async Task Several_new_employees_in_a_row_open_only_the_last_one_without_exceptions()
    {
        Show();
        for (var i = 0; i < 4; i++)
            await _main.Employees.NewEmployeeCommand.ExecuteAsync(null);

        var act = () => Dispatcher.UIThread.RunJobs();
        act.Should().NotThrow();

        var created = _service.Employees.Where(e => e.FullName == "Yangi xodim").OrderBy(e => e.TabelNo).ToList();
        created.Should().HaveCount(4);
        EditingRow.Employee.Should().Be(created[^1]);
        EditingBox().Text.Should().Be("Yangi xodim");
    }

    /// <summary>Yangi xodim → tahrir post'i ishlashidan oldin Rows qayta qurildi (filtr / Load) → istisno yo'q, yangi qator ochiladi.</summary>
    [AvaloniaFact]
    public async Task Name_edit_survives_a_rebuild_before_the_deferred_post_runs()
    {
        Show();
        await _main.Employees.NewEmployeeCommand.ExecuteAsync(null);
        _main.Employees.Load(); // eski qator obyekti endi Rows'da yo'q

        var act = () => Dispatcher.UIThread.RunJobs();
        act.Should().NotThrow();

        EditingRow.Employee.FullName.Should().Be("Yangi xodim");
        EditingBox().Text.Should().Be("Yangi xodim");
    }

    /// <summary>Tahrir post'i ishlashidan oldin qator ro'yxatdan chiqib ketdi (qidiruv) — jim o'tadi.</summary>
    [AvaloniaFact]
    public async Task Name_edit_is_skipped_when_the_new_row_is_filtered_out_before_the_post_runs()
    {
        Show();
        await _main.Employees.NewEmployeeCommand.ExecuteAsync(null);
        _main.Employees.SearchText = "Олим"; // Load: yangi xodim ko'rinmaydi

        var act = () => Dispatcher.UIThread.RunJobs();
        act.Should().NotThrow();
        _main.Employees.Rows.Should().NotContain(r => r.IsEditing);
    }
}
