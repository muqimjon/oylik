using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Data;
using Oylik.Desktop.Resources;
using Oylik.Desktop.ViewModels;
using Oylik.Desktop.Views;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Jadval tahrir oynasi: tur (Hafta kunlari ↔ Navbatma-navbat) almashganda oyna balandligi o'zgarmaydi, tugmalar siljimaydi;
/// yashirin variant bosilmaydi va fokus olmaydi.
/// </summary>
public sealed class ScheduleEditLayoutTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-schedule-edit-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private ScheduleEditWindow? _window;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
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

    private void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        _window!.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Switching_the_kind_keeps_the_window_height_and_the_buttons_in_place()
    {
        var vm = new ScheduleEditViewModel(_main, null);
        _window = new ScheduleEditWindow { DataContext = vm };
        _window.Show();
        Pump();

        var save = _window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == Strings.Save);
        var week = _window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "WeekDaysPanel");
        var cycle = _window.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "CyclePanel");
        Point SavePosition() => save.TranslatePoint(default, _window)!.Value;

        vm.IsWeekly.Should().BeTrue();
        var height = _window.Bounds.Height;
        var position = SavePosition();
        week.IsEffectivelyEnabled.Should().BeTrue();
        cycle.IsEffectivelyEnabled.Should().BeFalse("yashirin variant fokus olmaydi");
        cycle.IsHitTestVisible.Should().BeFalse();
        cycle.Opacity.Should().Be(0);

        foreach (var isCycle in new[] { true, false, true })
        {
            vm.IsCycle = isCycle;
            Pump();
            _window.Bounds.Height.Should().BeApproximately(height, 0.5, $"IsCycle={isCycle}: oyna balandligi sakramasin");
            SavePosition().Should().Be(position, "tugmalar siljimaydi");
            week.IsEffectivelyEnabled.Should().Be(!isCycle);
            cycle.IsEffectivelyEnabled.Should().Be(isCycle);
            (isCycle ? cycle : (Control)week).Opacity.Should().Be(1);
            (isCycle ? (Control)week : cycle).Opacity.Should().Be(0);
        }
    }
}
