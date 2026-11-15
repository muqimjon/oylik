using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oylik.Data;
using Oylik.Data.Sync;
using Oylik.Desktop.Resources;
using Serilog;

namespace Oylik.Desktop.Services;

/// <summary>
/// TZ 6 "Desktop sinxronizatsiya": jo'natilmagan qo'lda tuzatishlar → server, `GET events?sinceSeq` → lokal upsert,
/// qurilmalar ro'yxati. Xodim o'zgarsa 5 s debounce bilan `PUT employees`. Server yo'q bo'lsa jim ishlaydi (dialog yo'q).
/// Bosqich 4: qachon — <see cref="SyncPacer"/> (sozlamadagi polling oralig'i; SignalR ulangan bo'lsa server turtkisi
/// bilan darhol, aks holda sekin xavfsizlik ritmi). Agent ishlayotganda hub'ni agent ochadi — desktop ochmaydi.
/// </summary>
public sealed partial class SyncService : ObservableObject
{
    /// <summary>Sinxron tsiklining eng uzun pauzasi (agent holatini tekshirish ham shu ritmda).</summary>
    public static readonly TimeSpan LoopCheck = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan EmployeesDebounce = TimeSpan.FromSeconds(5);

    private readonly PayrollService _service;
    private readonly Func<Func<Task>, Task> _runDb;
    private readonly SyncPacer _pacer = new();
    private readonly RealtimeChannel _hub;
    private CancellationTokenSource? _loop;
    private DispatcherTimer? _employeesTimer;
    private readonly ServerSync _sync;
    private bool _syncing;
    private bool _syncAgain;

    private readonly Func<bool> _agentRunning;

    /// <param name="runDb">Bazaga yozuvchi amallar shu orqali (bitta DbContext — ketma-ket).</param>
    /// <param name="agentRunning">Bosqich 2: fon agenti ishlayaptimi — bo'lsa serverga agent ulanadi, desktop faqat holatni ko'rsatadi.</param>
    public SyncService(PayrollService service, Func<Func<Task>, Task> runDb, Func<bool>? agentRunning = null)
    {
        _service = service;
        _runDb = runDb;
        _agentRunning = agentRunning ?? (() => false);
        _sync = new ServerSync(service, runDb);
        _hub = new RealtimeChannel(log: m => Log.Warning("{Message}", m));
        // Hub hodisalari SignalR oqimida — UI oqimiga o'tkaziladi (Settings va holat shu yerda).
        _hub.Nudged += n => Dispatcher.UIThread.Post(() =>
        {
            if (SyncPacer.Wants(n, _service.Settings.LastEventSeq))
                _pacer.Nudge();
        });
        _hub.StateChanged += (from, to) => Dispatcher.UIThread.Post(() =>
        {
            _pacer.StateChanged(_service.Settings, from, to);
            Realtime = to;
        });
        service.EmployeesChanged += (_, _) =>
        {
            _sync.EmployeesDirty = true;
            if (_employeesTimer is null || !IsConfigured)
                return;
            _employeesTimer.Stop();
            _employeesTimer.Start();
        };
    }

    /// <summary>Bosqich 3: serverdan (boshqa zavoddan) kelgan yangi/o'zgargan xodimlar — shu zavod terminaliga yoziladi.</summary>
    public Func<EmployeePullResult, Task>? EmployeesPulled
    {
        get => _sync.EmployeesPulled;
        set => _sync.EmployeesPulled = value;
    }

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = Strings.ServerNotConfigured;
    [ObservableProperty] private string? _lastError;

    /// <summary>Bosqich 4: real-time kanal holati (agent rejimida — Off, hub'ni agent ochadi).</summary>
    [ObservableProperty] private RealtimeState _realtime;

    /// <summary>Server sinxronini fon agenti qilyapti.</summary>
    [ObservableProperty] private bool _isAgentMode;

    /// <summary>Bosqich 4: 🟢 real-time / 🟡 polling / 🔴 oflayn (server sozlanmagan — None).</summary>
    [ObservableProperty] private SyncIndicator _indicator;
    [ObservableProperty] private string _indicatorText = "";

    public bool IsRealtimeIndicator => Indicator == SyncIndicator.Realtime;
    public bool IsPollingIndicator => Indicator == SyncIndicator.Polling;
    public bool IsOfflineIndicator => Indicator == SyncIndicator.Offline;

    partial void OnIndicatorChanged(SyncIndicator value)
    {
        OnPropertyChanged(nameof(IsRealtimeIndicator));
        OnPropertyChanged(nameof(IsPollingIndicator));
        OnPropertyChanged(nameof(IsOfflineIndicator));
    }

    partial void OnRealtimeChanged(RealtimeState value) => UpdateStatus();

    /// <summary>Agent rejimida real-time holati (agent yozgan fayldan; MainWindowViewModel beradi).</summary>
    public Func<RealtimeState>? AgentRealtime { get; init; }

    /// <summary>Joriy real-time holati: agent rejimida — agentniki, aks holda — o'zimizniki.</summary>
    public RealtimeState EffectiveRealtime => IsAgentMode ? AgentRealtime?.Invoke() ?? RealtimeState.Off : Realtime;

    public static SyncIndicator IndicatorOf(bool configured, bool connected, RealtimeState realtime) =>
        SyncIndicators.Of(configured, connected, realtime);

    /// <summary>Real-time/polling sozlamasi saqlandi — darhol qo'llanadi (sinxron → hub ochiladi/yopiladi, yangi ritm).</summary>
    public void ApplyPollingSettings() => _pacer.Now();

    /// <summary>Sinxronizatsiyadan keyin (yangi voqealar bo'lishi mumkin) — ekranlar yangilanadi.</summary>
    public event EventHandler? Synced;

    /// <summary>6.1: lokal yoki global manzil (kamida bittasi) va API kalit.</summary>
    public bool IsConfigured =>
        (_service.Settings.LocalServerUrl is { Length: > 0 } || _service.Settings.ServerUrl is { Length: > 0 }) && ApiKey is not null;

    public string? ApiKey => SecretProtector.Unprotect(_service.Settings.ApiKey);

    /// <summary>Testlar uchun: server bilan xotiradagi HttpClient orqali gaplashish.</summary>
    public HttpClient? Http { get; init; }

    private ServerConnection? _connection;

    /// <summary>Lokal → global tanlovi shu obyektda (lokal qayta tekshiruv vaqti saqlanadi); sozlama o'zgarsa — Reset().</summary>
    public ServerConnection? Connection => _connection ??= IsConfigured
        ? new ServerConnection(_service.Settings.LocalServerUrl, _service.Settings.ServerUrl, ApiKey, TimeProvider.System, Http is null ? null : _ => Http)
        : null;

    /// <summary>Hozir qaysi manzil orqali ulangan (sidebar/Sozlamalar holati).</summary>
    public ServerRoute Route => IsConnected ? _connection?.Route ?? ServerRoute.None : ServerRoute.None;

    /// <summary>Fon tsikli (UI oqimida): <see cref="SyncPacer"/> bo'yicha sinxron va xodimlar uchun 5 s debounce.</summary>
    public void Start()
    {
        _employeesTimer = new DispatcherTimer { Interval = EmployeesDebounce };
        _employeesTimer.Tick += async (_, _) =>
        {
            _employeesTimer.Stop();
            await SyncNowAsync();
        };
        UpdateStatus();
        _loop?.Cancel();
        _loop = new CancellationTokenSource();
        _pacer.Now();
        _ = LoopAsync(_loop.Token);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_pacer.IsDue)
                    await SyncNowAsync();
                await _pacer.WaitAsync(LoopCheck, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Sinxron tsikli xatosi");
                _pacer.Synced(_service.Settings, _hub.State); // tsikl aylanib qolmasin
            }
        }
    }

    public void Stop()
    {
        _loop?.Cancel();
        _loop = null;
        _employeesTimer?.Stop();
        _ = _hub.DisposeAsync().AsTask();
    }

    /// <summary>Ulanish o'zgardi: xodimlar to'liq qayta jo'natiladi.</summary>
    public void Reset()
    {
        _connection = null;
        _sync.EmployeesDirty = true;
        IsConnected = false;
        LastError = null;
        UpdateStatus();
        _pacer.Now(); // yangi manzil/kalit/polling sozlamasi — darhol sinxron va hub qayta ulanadi
    }

    public async Task SyncNowAsync()
    {
        if (_syncing)
        {
            _syncAgain = true;
            return;
        }
        var connection = Connection;
        if (connection is null)
        {
            IsConnected = false;
            await _hub.EnsureAsync(null, null, enabled: false);
            UpdateStatus();
            _pacer.Synced(_service.Settings, _hub.State);
            return;
        }
        if (_agentRunning())
        {
            // Agent birlamchi: desktopdagi qo'lda tuzatishlar (PendingPush) va xodimlar bazadan agent orqali ketadi; hub ham agentda.
            IsAgentMode = true;
            await _hub.EnsureAsync(null, null, enabled: false);
            IsConnected = _service.Settings.LastSyncAt is { } last
                          && TimeProvider.System.GetUtcNow() - last <= SyncPacer.StaleAfter(_service.Settings);
            LastError = null;
            UpdateStatus();
            Synced?.Invoke(this, EventArgs.Empty);
            _pacer.Synced(_service.Settings, _hub.State);
            return;
        }
        IsAgentMode = false;

        _syncing = true;
        try
        {
            do
            {
                _syncAgain = false;
                await connection.RunAsync(client => _sync.RunAsync(client));
            }
            while (_syncAgain);
            IsConnected = true;
            LastError = null;
            // Server javob berdi — real-time kanalni (yana) ochamiz yoki sozlamada o'chirilgan bo'lsa yopamiz.
            // (Testlarda — xotiradagi HttpClient — hub ochilmaydi: real-time agent/server testlarida tekshiriladi.)
            await _hub.EnsureAsync(connection.HubBaseUrl, connection.ApiKey, _service.Settings.RealtimeEnabled && Http is null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ServerException or System.Text.Json.JsonException)
        {
            IsConnected = false;
            LastError = ex.Message;
            Log.Warning("Sinxronizatsiya: {Error}", ex.Message);
        }
        catch (Exception ex)
        {
            IsConnected = false;
            LastError = ex.Message;
            Log.Error(ex, "Sinxronizatsiya xatosi");
        }
        finally
        {
            _syncing = false;
            _pacer.Synced(_service.Settings, _hub.State);
            UpdateStatus();
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    public void UpdateStatus()
    {
        OnPropertyChanged(nameof(IsConfigured));
        Indicator = IndicatorOf(IsConfigured, IsConnected, EffectiveRealtime);
        IndicatorText = Strings.SyncIndicatorText(Indicator);
        if (!IsConfigured)
        {
            StatusText = Strings.ServerNotConfigured;
            return;
        }
        var last = _service.Settings.LastSyncAt;
        if (IsAgentMode)
        {
            StatusText = Strings.ServerViaAgent(last?.ToLocalTime());
            return;
        }
        var device = _service.Devices.Where(d => d.IsActive && d.LastSeenAt is not null).MaxBy(d => d.LastSeenAt);
        OnPropertyChanged(nameof(Route));
        StatusText = Strings.ServerStatus(Route, last?.ToLocalTime(), device?.Name, device?.LastSeenAt?.ToLocalTime());
    }
}
