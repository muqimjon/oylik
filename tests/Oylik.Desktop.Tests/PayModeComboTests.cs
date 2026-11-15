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

/// <summary>
/// Xodimlar → «Hisob usuli» ComboBox: sichqoncha bilan tanlangan qiymat BIRINCHI urinishda saqlanadi (regression —
/// saqlashdan keyingi Refresh ItemsSource'ni yangi massivga almashtirib, tanlovni eski qiymatga qaytarardi).
/// </summary>
public sealed class PayModeComboTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-paymode-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private Window _window = null!;
    private EmployeesView _view = null!;
    private Employee _olim = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        _olim = await _service.CreateEmployeeAsync("Олим ака", 6_000_000, null, null);
        await _service.CreateEmployeeAsync("Санжар", 5_000_000, null, null);
        _main.RefreshBranchOptions();
        _main.Employees.Load();
        _view = new EmployeesView { DataContext = _main.Employees };
        _window = new Window { Content = _view, Width = 1400, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
    }

    public Task DisposeAsync()
    {
        _window.Close();
        _main.Dispose();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private EmployeeRowViewModel Row => _main.Employees.Rows.Single(r => r.Employee.Id == _olim.Id);

    private ComboBox Combo() => _view.GetVisualDescendants().OfType<ComboBox>()
        .Single(c => c.DataContext == Row && c.ItemsSource is IReadOnlyList<string>);

    private void Click(Visual target)
    {
        var root = (Window)target.GetVisualRoot()!;
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root)!.Value;
        root.MouseDown(p, MouseButton.Left);
        root.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void Choose(int index)
    {
        Click(Combo());
        Combo().IsDropDownOpen.Should().BeTrue("bir bosishda ochiladi");
        Click((ComboBoxItem)Combo().ContainerFromIndex(index)!);
    }

    [AvaloniaFact]
    public void Pay_mode_choice_sticks_on_first_try_both_ways()
    {
        Choose(1);
        _olim.PayMode.Should().Be(PayMode.Schedule, "birinchi urinishda saqlanadi");
        Combo().SelectedIndex.Should().Be(1, "tanlov eski qiymatga qaytmaydi");

        Choose(0);
        _olim.PayMode.Should().Be(PayMode.Daily);
        Combo().SelectedIndex.Should().Be(0);
    }

    [AvaloniaFact]
    public void Choices_are_stable_and_renewed_only_on_language_change()
    {
        var before = _main.Employees.PayModeChoices;
        Row.Refresh();
        _main.Employees.PayModeChoices.Should().BeSameAs(before, "Refresh ItemsSource'ni almashtirmasin");

        Strings.SetLanguage(UiLanguage.Ru);
        try
        {
            _main.Employees.RefreshTexts();
            _main.Employees.PayModeChoices.Should().NotBeSameAs(before).And.Contain(Strings.PayModeSchedule);
        }
        finally
        {
            Strings.SetLanguage(UiLanguage.UzLatn);
        }
    }
}
