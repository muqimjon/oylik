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

/// <summary>
/// R5/R8 (mijoz talabi): Oylik yuqori panelida bitta asosiy tugma — ochiq oy: «Oyni yopish», yopiq oxirgi oy: «Yangi oy», yopiq eski oy: «Qayta ochish»;
/// ochiq oy bor ekan yangi oy ochilmaydi (Oylar ekranida ham).
/// </summary>
public sealed class PeriodActionTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-period-action-" + Guid.NewGuid().ToString("N"));
    private readonly CountingDialogs _dialogs = new();
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private Window _window = null!;
    private Button _action = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths, _dialogs) { NoSync = true };
        await _main.InitializeAsync();
        await _service.CreateEmployeeAsync("Олим ака", 6_000_000, null, null);
        await _service.CreatePeriodAsync(new MonthKey(2026, 10));
        _main.Payroll.Load();

        var view = new PayrollView { DataContext = _main.Payroll };
        _window = new Window { Content = view, Width = 1400, Height = 700 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _action = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PeriodActionButton");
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
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private async Task ClickActionAsync()
    {
        Dispatcher.UIThread.RunJobs();
        var p = _action.TranslatePoint(new Point(_action.Bounds.Width / 2, _action.Bounds.Height / 2), _window)!.Value;
        _window.MouseMove(p);
        _window.MouseDown(p, MouseButton.Left);
        _window.MouseUp(p, MouseButton.Left);
        await PumpAsync();
    }

    private string? ActionText => _action.Content as string;

    [AvaloniaFact]
    public async Task Single_button_closes_the_open_month_then_opens_a_new_one()
    {
        _action.IsEffectivelyVisible.Should().BeTrue();
        ActionText.Should().Be(Strings.ClosePeriod);
        _main.Payroll.Period!.Key.Should().Be(new MonthKey(2026, 10));

        await ClickActionAsync(); // yopish: tasdiq → yopiladi
        _service.FindPeriod(new MonthKey(2026, 10))!.IsClosed.Should().BeTrue();
        _action.IsEffectivelyVisible.Should().BeTrue("yopiq oxirgi oy — yangi oy ochish mumkin");
        ActionText.Should().Be(Strings.NewPeriod);

        await ClickActionAsync(); // yangi oy: tasdiq → noyabr ochiladi
        _service.FindPeriod(new MonthKey(2026, 11)).Should().NotBeNull();
        _main.Payroll.Period!.Key.Should().Be(new MonthKey(2026, 11));
        ActionText.Should().Be(Strings.ClosePeriod);
        _dialogs.Confirms.Should().Be(2);

        _main.Payroll.PrevMonthCommand.Execute(null); // yopiq, oxirgisi emas — qayta ochish (R8)
        Dispatcher.UIThread.RunJobs();
        _main.Payroll.Period!.Key.Should().Be(new MonthKey(2026, 10));
        _action.IsEffectivelyVisible.Should().BeTrue();
        ActionText.Should().Be(Strings.ReopenPeriod);
    }

    [AvaloniaFact]
    public async Task Periods_screen_new_month_is_refused_while_a_month_is_open()
    {
        _main.Periods.Load();
        await _main.Periods.NewPeriodCommand.ExecuteAsync(null);

        _main.StatusError.Should().Be(Strings.OpenPeriodFirst(new MonthKey(2026, 10)));
        _dialogs.Confirms.Should().Be(0, "tasdiq so'ralmaydi");
        _service.Periods.Should().ContainSingle();

        var act = () => _service.CreatePeriodAsync(new MonthKey(2026, 11)); // Data qatlami ham rad etadi
        (await act.Should().ThrowAsync<DomainException>()).Which.Error.Should().Be(DomainError.OpenPeriodExists);
    }

    [AvaloniaFact]
    public async Task Periods_screen_new_month_button_is_disabled_while_a_month_is_open()
    {
        _main.Periods.Load();
        _main.Periods.NewPeriodCommand.CanExecute(null).Should().BeFalse("Oktabr ochiq (R5)");
        _main.Periods.NewPeriodTip.Should().Be(Strings.OpenPeriodFirst(new MonthKey(2026, 10)));

        var view = new PeriodsView { DataContext = _main.Periods };
        var window = new Window { Content = view, Width = 1400, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == _main.Periods.NewPeriodCommand);
        button.IsEffectivelyEnabled.Should().BeFalse();
        ToolTip.GetTip(button).Should().Be(Strings.OpenPeriodFirst(new MonthKey(2026, 10)));
        ToolTip.GetShowOnDisabled(button).Should().BeTrue();

        _main.Periods.Selected = _main.Periods.Items.Single();
        await _main.Periods.CloseCommand.ExecuteAsync(null); // hammasi yopiq → faol
        Dispatcher.UIThread.RunJobs();
        _service.FindPeriod(new MonthKey(2026, 10))!.IsClosed.Should().BeTrue();
        _main.Periods.NewPeriodCommand.CanExecute(null).Should().BeTrue();
        _main.Periods.NewPeriodTip.Should().BeNull();
        button.IsEffectivelyEnabled.Should().BeTrue();

        _main.Periods.Selected = _main.Periods.Items.Single();
        await _main.Periods.ReopenCommand.ExecuteAsync(null); // qayta ochildi → yana o'chiq
        Dispatcher.UIThread.RunJobs();
        _main.Periods.NewPeriodCommand.CanExecute(null).Should().BeFalse();
        button.IsEffectivelyEnabled.Should().BeFalse();
        window.Close();
    }

    /// <summary>Oktabr va Noyabr yopiq, Dekabr ochiq (R5 tartibida).</summary>
    private async Task CloseOctoberAndNovemberAsync()
    {
        await _service.ClosePeriodAsync(_service.FindPeriod(new MonthKey(2026, 10))!);
        await _service.ClosePeriodAsync(await _service.CreatePeriodAsync(new MonthKey(2026, 11)));
        await _service.CreatePeriodAsync(new MonthKey(2026, 12));
    }

    [AvaloniaFact]
    public async Task Closed_month_that_is_not_the_latest_offers_reopen_and_stays_on_that_month()
    {
        await CloseOctoberAndNovemberAsync();
        _main.Payroll.SelectedKey = new MonthKey(2026, 10);
        _main.Payroll.Load();
        Dispatcher.UIThread.RunJobs();

        _main.Payroll.HasPeriodAction.Should().BeTrue();
        _action.IsEffectivelyVisible.Should().BeTrue();
        ActionText.Should().Be(Strings.ReopenPeriod);

        await ClickActionAsync(); // tasdiq → Oktabr va Noyabr ochiladi (zanjir)
        _dialogs.LastConfirm.Should().Contain(Strings.Month(new MonthKey(2026, 11)), "zanjirdagi keyingi oy tasdiqda ko'rsatiladi");
        _service.FindPeriod(new MonthKey(2026, 10))!.IsClosed.Should().BeFalse();
        _service.FindPeriod(new MonthKey(2026, 11))!.IsClosed.Should().BeFalse();
        _main.Payroll.Period!.Key.Should().Be(new MonthKey(2026, 10), "shu oyda qoladi");
        ActionText.Should().Be(Strings.ClosePeriod);
        _main.Payroll.Main.CanEdit.Should().BeTrue();

        _main.Payroll.NextMonthCommand.Execute(null); // Noyabr ochiq, lekin Oktabr ham ochiq — yopish rad (R6.5)
        Dispatcher.UIThread.RunJobs();
        _main.Payroll.Period!.Key.Should().Be(new MonthKey(2026, 11));
        await ClickActionAsync();
        _main.StatusError.Should().Be(Strings.Domain(new DomainException(DomainError.PreviousPeriodOpen, "", new MonthKey(2026, 10))));
        _service.FindPeriod(new MonthKey(2026, 11))!.IsClosed.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Periods_screen_can_reopen_every_closed_month()
    {
        await CloseOctoberAndNovemberAsync();
        _main.Periods.Load();
        foreach (var item in _main.Periods.Items)
        {
            _main.Periods.Selected = item;
            _main.Periods.ReopenCommand.CanExecute(null).Should().Be(item.IsClosed, item.Period.Key.ToString());
        }
        _main.Periods.Items.Count(i => i.IsClosed).Should().Be(2);
    }

    private sealed class CountingDialogs : IDialogs
    {
        public int Confirms { get; private set; }
        public string? LastConfirm { get; private set; }

        public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false)
        {
            Confirms++;
            LastConfirm = message;
            return Task.FromResult(true);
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
