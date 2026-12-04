using System.Net;
using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Oylik.Data;
using Oylik.Data.Sync;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Tests;

/// <summary>
/// #5 (Bosqich 4): har ishga tushirishda «uzilgan» ko'rinmasin — ⚪ ulanmoqda → 🟢/🟡/🔴; saqlangan kalit bo'lsa ro'yxat formasi qaytmaydi.
/// </summary>
public sealed class SyncStatusTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-syncstatus-tests-" + Guid.NewGuid().ToString("N"));
    private AppPaths _paths = null!;
    private PayrollService _service = null!;
    private readonly RecordingHandler _handler = new();

    public async Task InitializeAsync()
    {
        _paths = new AppPaths(_home);
        _paths.EnsureCreated();
        _service = new PayrollService(_paths, TimeProvider.System);
        await _service.InitializeAsync(dailyBackup: false);
    }

    public Task DisposeAsync()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private async Task<SyncService> ConfiguredAsync()
    {
        await _service.SaveServerConnectionAsync("http://oylik.test", null, SecretProtector.Protect("test-api-key"));
        return new SyncService(_service, f => f()) { Http = new HttpClient(_handler) };
    }

    [AvaloniaFact]
    public async Task Before_the_first_answer_it_says_connecting_not_offline()
    {
        var sync = await ConfiguredAsync();
        sync.UpdateStatus();
        sync.Indicator.Should().Be(SyncIndicator.Connecting, "ishga tushdi, javob hali yo'q — qizil «uzilgan» emas");
        sync.IsConnectingIndicator.Should().BeTrue();
        sync.IsOfflineIndicator.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Key_of_another_windows_user_keeps_the_settings_and_says_why()
    {
        // Boshqa foydalanuvchi DPAPI bilan shifrlagan kalit — shu foydalanuvchi ocha olmaydi
        await _service.SaveServerConnectionAsync("http://oylik.test", null, "dpapi:" + Convert.ToBase64String(new byte[64]));
        var main = new MainWindowViewModel(_service, _paths) { NoSync = true };
        await main.InitializeAsync();
        main.Settings.Load();

        main.Sync.IsKeyForeign.Should().BeTrue();
        main.Sync.IsConfigured.Should().BeFalse();
        main.Settings.IsServerConfigured.Should().BeTrue("ro'yxat/ulanish formasi qaytmaydi");
        main.Settings.ServerMessage.Should().Be(Strings.ApiKeyForeignUser);
        main.Sync.StatusText.Should().Be(Strings.ApiKeyForeignUser);
        main.Sync.Indicator.Should().Be(SyncIndicator.Offline);

        await main.Settings.ConnectCommand.ExecuteAsync(null); // «Manzillarni saqlash» — qayta ro'yxat so'ramaydi
        main.Settings.ServerMessage.Should().Be(Strings.ApiKeyForeignUser);
        main.Dispose();
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
