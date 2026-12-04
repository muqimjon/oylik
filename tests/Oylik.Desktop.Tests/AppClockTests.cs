using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Davomat oyi va avans sanasi tizim soatidan (DateTime.Now) emas, dastur soatidan (TimeProvider, <c>--now</c>) olinadi.
/// Soxta soat haqiqiy sanadan boshqa oyda (2026-10-13 10:30 +05:00).
/// </summary>
public sealed class AppClockTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 10, 30, 0, TimeSpan.FromHours(5));
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-clock-tests-" + Guid.NewGuid().ToString("N"));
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
        _service = new PayrollService(paths, new FixedClock(Now));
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

    [AvaloniaFact]
    public async Task Attendance_opens_on_the_month_of_the_app_clock()
    {
        _main.Attendance.Month.Should().Be(new MonthKey(2026, 10), "dastur soati — Oktabr (tizim soati boshqa oy bo'lsa ham)");
        await _main.Attendance.LoadAsync();
        _main.Attendance.Month.Should().Be(new MonthKey(2026, 10));
    }

    [AvaloniaFact]
    public async Task Advance_date_defaults_to_app_today_in_the_current_month_else_the_first_day()
    {
        var employee = await _service.CreateEmployeeAsync("Сардор", 6_000_000, null, null);
        var sep = await _service.CreatePeriodAsync(new MonthKey(2026, 9));
        var other = new AdvancesViewModel(_main, sep, sep.FindLine(employee.Id)!, employee);
        other.NewDate.Should().Be(new DateTime(2026, 9, 1), "boshqa oy — oyning 1-kuni");
        await _service.ClosePeriodAsync(sep);

        var oct = await _service.CreatePeriodAsync(new MonthKey(2026, 10));
        var line = oct.FindLine(employee.Id)!;
        var current = new AdvancesViewModel(_main, oct, line, employee);
        current.NewDate.Should().Be(new DateTime(2026, 10, 13), "bugun — dastur soati bo'yicha");

        // Sana tozalangan bo'lsa ham — dastur soatidagi bugun
        current.NewDate = null;
        current.NewAmountText = "100000";
        await current.AddCommand.ExecuteAsync(null);
        line.Advances.Should().ContainSingle().Which.Date.Should().Be(new DateOnly(2026, 10, 13));
    }
}
