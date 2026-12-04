using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using Oylik.Data;
using Oylik.Desktop.Services;

namespace Oylik.Desktop.Tests;

/// <summary>
/// #4 (Bosqich 4): manzillarni saqlash → Reset() → sinxron "vaqti keldi" bo'ladi, shu paytda boshqa sinxron ketayotgan bo'lsa,
/// fon tsikli UI oqimida to'xtovsiz aylanib dasturni qotirib qo'yardi (mijozda — «dastur yopilib qoladi»).
/// </summary>
public sealed class SyncLoopTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-syncloop-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private readonly GateHandler _handler = new();
    private SyncService _sync = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        await _service.InitializeAsync(dailyBackup: false);
        await _service.SaveServerConnectionAsync("http://oylik.test", null, SecretProtector.Protect("test-api-key"));
        _sync = new SyncService(_service, f => f()) { Http = new HttpClient(_handler) };
    }

    public Task DisposeAsync()
    {
        _sync.Stop();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Sync_requested_while_one_is_running_waits_for_it_instead_of_returning_at_once()
    {
        var first = _sync.SyncNowAsync();
        await _handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // birinchi sinxron serverda "osilib" turibdi

        var second = _sync.SyncNowAsync();
        second.IsCompleted.Should().BeFalse("darhol qaytsa, fon tsikli UI oqimida aylanib qoladi");

        _handler.Release.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [AvaloniaFact]
    public async Task Saving_addresses_during_a_running_sync_keeps_the_ui_thread_free()
    {
        _sync.Start();
        await _handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // tsikl sinxronni boshladi, javob kutyapti

        // ConnectAsync: manzil saqlandi → Reset() (sinxron "vaqti keldi") → SyncNowAsync
        _sync.Reset();
        var connect = _sync.SyncNowAsync();

        // UI oqimi bo'sh bo'lsa, navbatdagi ish bajariladi (qotib qolganda — hech qachon)
        var uiAlive = new TaskCompletionSource();
        Dispatcher.UIThread.Post(() => uiAlive.TrySetResult(), DispatcherPriority.Input);
        await uiAlive.Task;

        _handler.Release.TrySetResult();
        await connect.WaitAsync(TimeSpan.FromSeconds(10));
        _sync.IsConnected.Should().BeFalse("503 — xato holat ko'rsatiladi, dastur ishlashda davom etadi");
        _sync.LastError.Should().NotBeNullOrEmpty();
    }

    /// <summary>Birinchi so'rovni <see cref="Release"/> gacha ushlab turadi; javob — 503 (sinxron xato bilan tugaydi).</summary>
    private sealed class GateHandler : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
        }
    }
}
