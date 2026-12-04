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
using Oylik.Desktop.Services;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;
using Xunit.Abstractions;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Dialoglar haqiqiy oyna sifatida ochiladi (headless), test ularda yozadi va tugma bosadi — ViewModel'ni chetlab o'tmaydi.
/// </summary>
internal sealed class UiDialogs : IDialogs
{
    /// <summary>Ochilgan dialog oynasi bilan nima qilinadi (yozish, bosish). Tugagach oyna yopilmagan bo'lsa — yopiladi.</summary>
    public Func<Window, Task>? OnDialog { get; set; }

    public List<string> Confirmed { get; } = [];

    public async Task ShowDialogAsync(Window dialog)
    {
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        var handler = OnDialog ?? throw new InvalidOperationException($"Kutilmagan dialog: {dialog.GetType().Name}");
        OnDialog = null;
        await handler(dialog);
        if (!closed)
            dialog.Close();
    }

    public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false) { Confirmed.Add(message); return Task.FromResult(true); }
    public Task MessageAsync(string title, string message) => Task.CompletedTask;
    public Task<int> ChooseAsync(string title, string message, params string[] options) => Task.FromResult(0);
    public Task<string?> PickOpenExcelAsync() => Task.FromResult<string?>(null);
    public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
    public Task<string?> PickSaveExcelAsync(string suggestedName) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
    public Task<string?> PromptAsync(string title, string message, string? watermark = null) => Task.FromResult<string?>("izoh");
    public Task<string[]?> PromptFieldsAsync(string title, string message, params (string Label, string Value, string? Watermark)[] fields) =>
        Task.FromResult<string[]?>(fields.Select(f => f.Value).ToArray());
}

/// <summary>
/// To'liq UI oqimi (foydalanuvchi qiladigan ketma-ketlik, asosiy oyna va dialoglar orqali, sichqoncha/klaviatura bilan):
/// Oylik → «Yangi xodim» (ism + Oklad yoziladi) → Xodimlar → «Hisob usuli» = Jadval bo'yicha (ComboBox, sichqoncha) →
/// «Jadval» oynasi (shablon tanlanadi, sana — ochiq oy boshi) → Davomat (Keldi/Ketdi qo'lda) → Oylik → «Avans» oynasi →
/// qatordagi stavka, soat, Jami, Avans va Qoldiq aniq raqamlar bilan tekshiriladi.
/// Sana: 15.11.2026; oktyabr oyligi hali OCHIQ (odatiy holat — noyabr o'rtasida oktyabr hisoblanmoqda).
/// </summary>
public sealed class UiFlowTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly MonthKey October = new(2026, 10);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-uiflow-tests-" + Guid.NewGuid().ToString("N"));
    private readonly UiDialogs _dialogs = new();
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow _window = null!;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("UZ", TimeSpan.FromHours(5), "UZ", "UZ");
    }

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, new FixedClock(new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(5))));
        _main = new MainWindowViewModel(_service, paths, _dialogs) { NoSync = true };
        await _main.InitializeAsync();
        await _service.CreatePeriodAsync(October); // oktyabr oyligi ochiq (o'tgan oy, hali yopilmagan)
        _window = new MainWindow { DataContext = _main, Width = 1600, Height = 900 };
        _window.Show();
        _main.Navigate(Page.Payroll);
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

    // ---------- UI yordamchilari: haqiqiy sichqoncha va klaviatura ----------

    private static void Click(Visual target)
    {
        var root = (TopLevel)target.GetVisualRoot()!;
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root)!.Value;
        root.MouseDown(p, MouseButton.Left);
        root.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Tugmani bosadi va uning buyrug'i (async) tugashini kutadi.</summary>
    private static async Task ClickAsync(Button button)
    {
        button.IsEffectivelyEnabled.Should().BeTrue($"«{button.Content}» bosiladigan bo'lishi kerak");
        Click(button);
        if (button.Command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand { ExecutionTask: { } running })
            await running;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(TextBox box, string text)
    {
        box.Focus();
        Dispatcher.UIThread.RunJobs();
        box.SelectAll();
        ((TopLevel)box.GetVisualRoot()!).KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
        box.Text.Should().Be(text);
    }

    private static T Find<T>(Visual root, Func<T, bool> match) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().Single(match);

    private static Button ButtonFor(Visual root, System.Windows.Input.ICommand command) =>
        Find<Button>(root, b => ReferenceEquals(b.Command, command) && b.IsEffectivelyVisible);

    private static void Choose(ComboBox combo, int index)
    {
        Click(combo);
        combo.IsDropDownOpen.Should().BeTrue();
        Click((ComboBoxItem)combo.ContainerFromIndex(index)!);
    }

    [AvaloniaFact]
    public async Task Employee_added_switched_to_schedule_attended_and_advanced_all_through_the_ui()
    {
        // 1) Oylik → «Yangi xodim»: ism va Oklad (qisqa kiritish: 6 → 6 000 000)
        _main.Payroll.Period!.Key.Should().Be(October);
        _dialogs.OnDialog = async dialog =>
        {
            dialog.Should().BeOfType<NewEmployeeWindow>();
            var vm = (NewEmployeeViewModel)dialog.DataContext!;
            var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
            Type(boxes[0], "Нодир");
            Type(boxes[1], "6");
            vm.SalaryPreview.Should().Contain("6 000 000");
            await ClickAsync(ButtonFor(dialog, vm.AddCommand));
            vm.Error.Should().BeNull();
        };
        await _main.Payroll.NewEmployeeCommand.ExecuteAsync(null);
        var nodir = _service.Employees.Single(e => e.FullName == "Нодир");
        nodir.MonthlySalary.Should().Be(6_000_000);
        _main.Payroll.Rows.Should().Contain(r => r.Employee.Id == nodir.Id, "oktyabr oyligiga qator qo'shildi");

        // 2) Xodimlar → «Hisob usuli» ComboBox'ida «Jadval bo'yicha» (sichqoncha bilan)
        _main.Navigate(Page.Employees);
        Dispatcher.UIThread.RunJobs();
        var row = _main.Employees.Rows.Single(r => r.Employee.Id == nodir.Id);
        Choose(Find<ComboBox>(_window, c => c.DataContext == row && c.ItemsSource is IReadOnlyList<string>), (int)PayMode.Schedule);
        nodir.PayMode.Should().Be(PayMode.Schedule);

        // 3) «Jadval» oynasi: shablon tanlanadi, sana o'zi ochiq oy boshi (01.10.2026), [Biriktirish] → [Yopish]
        _dialogs.OnDialog = async dialog =>
        {
            dialog.Should().BeOfType<AssignScheduleWindow>();
            var vm = (AssignScheduleViewModel)dialog.DataContext!;
            var combo = Find<ComboBox>(dialog, c => ReferenceEquals(c.ItemsSource, vm.Choices));
            Choose(combo, vm.Choices.ToList().FindIndex(c => c.Schedule?.Id == WorkSchedule.SampleDaytimeId));
            Find<CalendarDatePicker>(dialog, p => p.SelectedDate == vm.EffectiveFrom).SelectedDate
                .Should().Be(new DateTime(2026, 10, 1), "birinchi jadval — eng erta ochiq oy boshidan");
            await ClickAsync(ButtonFor(dialog, vm.AssignCommand));
            vm.Error.Should().BeNull();
            await ClickAsync(ButtonFor(dialog, vm.DoneCommand));
        };
        await row.OpenScheduleCommand.ExecuteAsync(null);
        _service.AssignmentsOf(nodir.Id).Should().ContainSingle()
            .Which.EffectiveFrom.Should().Be(new DateOnly(2026, 10, 1));

        // 4) Davomat → oktyabr → 01.10 (payshanba) va 02.10 (juma): Keldi 08:00, Ketdi 17:00 (qo'lda)
        _main.Navigate(Page.Attendance);
        await _main.Attendance.LoadAsync();
        while (_main.Attendance.Month != October)
            await _main.Attendance.PrevMonthCommand.ExecuteAsync(null);
        foreach (var day in new[] { 1, 2 })
        {
            foreach (var (time, isIn) in new[] { ("08:00", true), ("17:00", false) })
            {
                var cell = _main.Attendance.Rows.Single(r => r.Employee.Id == nodir.Id).Cells.Single(c => c.Date == new DateOnly(2026, 10, day));
                _main.Attendance.SelectCell(cell);
                _main.Attendance.StartAddCommand.Execute(null);
                _main.Attendance.AddIsIn.Should().Be(isIn, "kun ichida birinchi — Keldi, keyin — Ketdi");
                _main.Attendance.AddTime = time;
                await _main.Attendance.SaveAddCommand.ExecuteAsync(null);
                _main.StatusError.Should().BeNull();
            }
        }

        // 5) Oylik → «Avans» oynasi: 200 (qisqa kiritish → 200 000) → [Qo'shish] → [Yopish]
        _main.Navigate(Page.Payroll);
        Dispatcher.UIThread.RunJobs();
        var payRow = _main.Payroll.Rows.Single(r => r.Employee.Id == nodir.Id);
        _dialogs.OnDialog = async dialog =>
        {
            dialog.Should().BeOfType<AdvancesWindow>();
            var vm = (AdvancesViewModel)dialog.DataContext!;
            Type(dialog.FindControl<TextBox>("AmountBox")!, "200");
            vm.AmountPreview.Should().Be("→ 200 000");
            await ClickAsync(ButtonFor(dialog, vm.AddCommand));
            vm.Error.Should().BeNull();
            await ClickAsync(ButtonFor(dialog, vm.DoneCommand));
        };
        await _main.Payroll.OpenAdvancesCommand.ExecuteAsync(payRow);
        Dispatcher.UIThread.RunJobs();

        // 6) Raqamlar. Oktyabr 2026: Du–Sh 27 ish kuni (yakshanbalar 4, 11, 18, 25) × 8 soat (09:00 smena − 1:00 tanaffus) = 216 soat.
        //    Stavka = 6 000 000 / 216 = 27 777,78 so'm/soat. Ishlangan: 2 kun × 8 soat = 16 soat.
        //    Jami = 6 000 000 × 960 / 12 960 = 444 444,44 → 444 444. Qoldiq = 444 444 − 200 000 = 244 444.
        payRow = _main.Payroll.Rows.Single(r => r.Employee.Id == nodir.Id);
        var line = payRow.Line;
        output.WriteLine($"Reja: {line.PlannedMinutes / 60m} soat; stavka: {line.HourlyRate:0.00} so'm/soat ('{payRow.DailyText}')");
        output.WriteLine($"Ishlangan: {line.WorkedMinutes / 60m} soat ('{payRow.DaysText}'); Jami: {line.Total} ('{payRow.TotalText}')");
        output.WriteLine($"Avans: {line.AdvanceTotal} ('{payRow.AdvanceText}'); Qoldiq: {line.Remainder} ('{payRow.RemainderText}')");

        payRow.IsSchedule.Should().BeTrue();
        line.PlannedMinutes.Should().Be(27 * 8 * 60);
        line.HourlyRate.Should().Be(6_000_000m / 216);
        Math.Round(line.HourlyRate, 2).Should().Be(27_777.78m);
        line.WorkedMinutes.Should().Be(2 * 8 * 60);
        line.Total.Should().Be(444_444);
        line.AdvanceTotal.Should().Be(200_000);
        line.Remainder.Should().Be(244_444);

        // Ekrandagi matn ham shu raqamlar (grid kataklari)
        payRow.TotalText.Should().Be("444 444");
        payRow.AdvanceText.Should().Be("200 000");
        payRow.RemainderText.Should().Be("244 444");
        payRow.DailyText.Should().Be("27 777,78");
        payRow.DaysText.Should().Be("16:00");
    }
}
