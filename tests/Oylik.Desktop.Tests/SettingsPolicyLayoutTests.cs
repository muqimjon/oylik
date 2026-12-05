using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Oylik.Data;
using Oylik.Data.Sync;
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

    /// <summary>
    /// «Server va telefon»: ulangan holatdagi uzun holat matni sarlavha ustiga chiqmaydi va karta chegarasidan oshmaydi
    /// (serversiz — matn to'g'ridan-to'g'ri beriladi).
    /// </summary>
    [AvaloniaTheory]
    [InlineData(1536, 792)]
    [InlineData(1280, 800)]
    public void Long_server_status_never_covers_the_section_title(int width, int height)
    {
        _window = new MainWindow { DataContext = _main, Width = width, Height = height };
        _window.Show();
        _main.Navigate(Page.Settings);
        _main.Sync.IndicatorText = Strings.SyncIndicatorText(SyncIndicator.Realtime);
        _main.Sync.StatusText = "Server: ulangan · lokal · oxirgi sinxron 05.12.2026 14:37 · Telefon: Qorovul-1, 05.12.2026 14:36 · Terminal: 2 ta, 2 tasi ulangan";
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();

        var title = Find<TextBlock>("ServerSectionTitle");
        var indicator = Find<TextBlock>("SyncIndicatorText");
        var status = Find<TextBlock>("SyncStatusText");
        status.Text.Should().Be(_main.Sync.StatusText);
        status.TextWrapping.Should().Be(Avalonia.Media.TextWrapping.Wrap);
        var card = status.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("card"));
        var inner = Rect(card).Deflate(card.Padding);
        foreach (var part in new[] { indicator, status })
        {
            var r = Rect(part);
            r.Intersects(Rect(title)).Should().BeFalse($"{part.Name} ({r}) sarlavha ({Rect(title)}) ustiga chiqmasin, {width}×{height}");
            r.Top.Should().BeGreaterThanOrEqualTo(Rect(title).Bottom);
            r.Right.Should().BeLessThanOrEqualTo(inner.Right + 0.5, "karta ichida");
        }
        Rect(indicator).Right.Should().BeLessThanOrEqualTo(Rect(status).Left, "indikator va holat matni ham ustma-ust emas");
    }

    private T Find<T>(string name) where T : Control =>
        _window!.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private Rect Rect(Visual v) => new(v.TranslatePoint(default, _window!)!.Value, v.Bounds.Size);
}
