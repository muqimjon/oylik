using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Core.Domain;
using Oylik.Data;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Davomat → katak → «Kun tafsiloti»: uzun qurilma nomi (server terminal nomi: «Terminal {model} · {seriya}»)
/// «Bekor qilish (sabab)» tugmasi ustiga chiqmaydi — nom qolgan joyga sig'adi («…»), tugma panel ichida to'liq ko'rinadi.
/// </summary>
public sealed class DayDetailLayoutTests : IAsyncLifetime
{
    private const string LongName = "Terminal DS-K1T343MX · DS-DEMO-0001";
    private static readonly TimeSpan Uz = TimeSpan.FromHours(5);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-daydetail-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow? _window;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("UZ", TimeSpan.FromHours(5), "UZ", "UZ");
    }

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, new FixedClock(new DateTimeOffset(2026, 10, 13, 10, 30, 0, Uz)));
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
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

    /// <remarks>Headless chizishda shrift o'lchami taxminiy (har harf ≈ shrift o'lchami) — shuning uchun tor oynada emas, 1536×792 da.</remarks>
    [AvaloniaFact]
    public async Task Long_device_name_never_covers_the_void_button()
    {
        const int width = 1536, height = 792;
        var employee = await _service.CreateEmployeeAsync("Дилмурод", 6_000_000, null, null);
        var terminal = new Device { Id = Guid.NewGuid(), Name = LongName, PairedAt = new DateTimeOffset(2026, 9, 1, 9, 0, 0, Uz) };
        var phone = new Device { Id = Guid.NewGuid(), Name = "Qorovul-1", PairedAt = new DateTimeOffset(2026, 9, 1, 9, 0, 0, Uz) };
        await _service.ReplaceDevicesAsync([terminal, phone]);
        AttendanceEvent Event(Device device, AttendanceEventType type, int hour, int minute) => new()
        {
            Id = Guid.NewGuid(), EmployeeId = employee.Id, Type = type, DeviceId = device.Id,
            OccurredAt = new DateTimeOffset(2026, 10, 10, hour, minute, 0, Uz), ReceivedAt = new DateTimeOffset(2026, 10, 10, hour, minute, 5, Uz),
        };
        await _service.ApplyServerEventsAsync([Event(phone, AttendanceEventType.In, 8, 2), Event(terminal, AttendanceEventType.Out, 18, 12)], 0);

        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Attendance);
        await _main.Attendance.LoadAsync();
        var cell = _main.Attendance.Rows.Single(r => r.Employee.Id == employee.Id).Cells.Single(c => c.Date == new DateOnly(2026, 10, 10));
        _main.Attendance.SelectCell(cell);
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();

        _main.Attendance.DayEvents.Should().HaveCount(2);
        var sources = _window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "EventSource").ToList();
        var buttons = _window.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "VoidEventButton").ToList();
        sources.Should().HaveCount(2);
        buttons.Should().HaveCount(2);
        var longSource = sources.Single(s => s.Text == LongName);
        ToolTip.GetTip(longSource).Should().Be(LongName, "to'liq nom ToolTip'da");
        longSource.TextTrimming.Should().Be(Avalonia.Media.TextTrimming.CharacterEllipsis);

        var viewport = longSource.FindAncestorOfType<ScrollViewer>()!;
        var panel = Rect(viewport);
        foreach (var (source, button) in sources.Zip(buttons))
        {
            button.IsVisible.Should().BeTrue();
            var b = Rect(button);
            var s = Rect(source);
            s.Intersects(b).Should().BeFalse($"«{source.Text}» ({s}) tugma ({b}) ustiga chiqmasin, oyna {width}×{height}");
            s.Right.Should().BeLessThanOrEqualTo(b.Left);
            b.Left.Should().BeGreaterThanOrEqualTo(panel.Left);
            b.Right.Should().BeLessThanOrEqualTo(panel.Right + 0.5, "tugma panel ichida to'liq ko'rinadi");
            b.Width.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - 0.5, "tugma qisilmagan");
        }
    }

    private Rect Rect(Visual v) => new(v.TranslatePoint(default, _window!)!.Value, v.Bounds.Size);
}
