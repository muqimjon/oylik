using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
/// Sozlamalar → Hisob siyosati → «Ortiqcha ish»: tanlangan variant matni ComboBox ichiga to'liq sig'adi (kesilmaydi) — uch tilda,
/// 1280 va 1536 oynada. Headless chizishda shrift o'lchami soxta — matn kengligi haqiqiy NotoSans bilan (SkiaSharp) o'lchanadi.
/// </summary>
public sealed class SettingsPolicyLayoutTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-settings-policy-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;
    private MainWindow? _window;

    public static TheoryData<UiLanguage, int, int> Cases()
    {
        var data = new TheoryData<UiLanguage, int, int>();
        foreach (var language in new[] { UiLanguage.UzLatn, UiLanguage.UzCyrl, UiLanguage.Ru })
        {
            data.Add(language, 1536, 792);
            data.Add(language, 1280, 800);
        }
        return data;
    }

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
        Strings.SetLanguage(UiLanguage.UzLatn);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static double TextWidth(string text, double size, Avalonia.Media.FontWeight weight)
    {
        var file = (int)weight >= 700 ? "NotoSans-Bold.ttf" : (int)weight >= 600 ? "NotoSans-SemiBold.ttf" : "NotoSans-Regular.ttf";
        using var face = SkiaSharp.SKTypeface.FromFile(Path.Combine(Repo(), "src", "Oylik.Desktop", "Assets", "Fonts", file));
        using var paint = new SkiaSharp.SKPaint { Typeface = face, TextSize = (float)size };
        return paint.MeasureText(text);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void Every_overtime_option_fits_in_the_combo_box(UiLanguage language, int width, int height)
    {
        Strings.SetLanguage(language);
        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Settings);
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();

        var combo = _window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "OvertimePolicyBox");
        var options = _main.Settings.OvertimeOptions;
        options.Should().HaveCount(3);
        for (var i = 0; i < options.Count; i++)
        {
            _main.Settings.OvertimePolicyIndex = i;
            Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();

            combo.SelectedItem.Should().Be(options[i]);
            ToolTip.GetTip(combo).Should().Be(options[i], "to'liq matn ToolTip'da");
            var presenter = combo.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "ContentPresenter");
            var text = presenter.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == options[i]);
            var room = presenter.Bounds.Width - presenter.Padding.Left - presenter.Padding.Right;
            var need = TextWidth(options[i], text.FontSize, text.FontWeight);
            need.Should().BeLessThanOrEqualTo(room, $"«{options[i]}» ({language}, {width}×{height}) ComboBox ichiga sig'sin");
        }
    }
}
