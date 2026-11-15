using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Oylik → «Summa» (Schedule qatorida soatlik stavka) 0 bo'lmasin: Xodimlar bo'limida Oklad + «Jadval bo'yicha» +
/// jadval biriktirilgandan keyin ochiq oy qatorida reja (PlannedMinutes) va stavka bor.
/// </summary>
public sealed class ScheduleRateTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-schedrate-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;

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
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        _main.Dispose();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<PayrollRowViewModel> AssignViaUiAsync(MonthKey openMonth)
    {
        await _service.CreatePeriodAsync(openMonth);
        var olim = await _service.CreateEmployeeInRosterAsync("Олим ака", 6_000_000, null, null);
        _main.Navigate(Page.Employees);
        var row = _main.Employees.Rows.Single(r => r.Employee.Id == olim.Id);
        row.PayModeIndex = (int)PayMode.Schedule;
        await Task.Yield();

        // Jadval oynasi — standart qiymatlar bilan (foydalanuvchi faqat shablonni tanlaydi)
        var dialog = new AssignScheduleViewModel(_main, olim);
        dialog.SelectedChoice = dialog.Choices.Single(c => c.Schedule?.Id == WorkSchedule.SampleDaytimeId);
        await dialog.AssignCommand.ExecuteAsync(null);
        dialog.Error.Should().BeNull();

        _main.Navigate(Page.Payroll);
        _main.Payroll.Period!.Key.Should().Be(openMonth);
        return _main.Payroll.Rows.Single(r => r.Employee.Id == olim.Id);
    }

    [AvaloniaFact]
    public async Task Current_month_open_has_hourly_rate()
    {
        var row = await AssignViaUiAsync(new MonthKey(2026, 11));
        row.IsSchedule.Should().BeTrue();
        row.Line.PlannedMinutes.Should().BeGreaterThan(0);
        row.Line.HourlyRate.Should().BeGreaterThan(0);
        row.DailyText.Should().NotBe("0");
    }

    [AvaloniaFact]
    public async Task Previous_month_still_open_also_gets_the_plan()
    {
        // Odatiy holat: noyabr o'rtasida oktyabr oyligi hali ochiq (hisoblanmoqda). Hisob usuli ochiq oylarning hammasiga
        // qo'llanadi (SetPayMode), demak birinchi jadval ham eng erta ochiq oy boshidan bo'lishi kerak — aks holda
        // oktyabr qatori «Jadval bo'yicha», lekin rejasiz: Summa 0.
        var row = await AssignViaUiAsync(new MonthKey(2026, 10));
        row.IsSchedule.Should().BeTrue();
        row.Line.PlannedMinutes.Should().BeGreaterThan(0);
        row.Line.HourlyRate.Should().BeGreaterThan(0);
    }

    [Fact]
    public void First_assignment_default_is_earliest_open_month_not_later_than_current()
    {
        var today = new DateOnly(2026, 11, 15);
        PayrollPeriod P(int y, int m, bool closed = false) => new() { Year = y, Month = m, Status = closed ? PeriodStatus.Closed : PeriodStatus.Open };
        AssignScheduleViewModel.FirstAssignmentDefault([], today).Should().Be(new DateOnly(2026, 11, 1));
        AssignScheduleViewModel.FirstAssignmentDefault([P(2026, 12)], today).Should().Be(new DateOnly(2026, 11, 1), "kelajak oy surmaydi");
        AssignScheduleViewModel.FirstAssignmentDefault([P(2026, 9, closed: true), P(2026, 10), P(2026, 11)], today)
            .Should().Be(new DateOnly(2026, 10, 1), "yopiq oy hisobga olinmaydi");
    }
}
