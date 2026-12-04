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
/// bilan darhol, aks holda sekin xavfsizlik ritmi). Bosqich 5 (zanjir): desktop FAQAT server bilan — agent bilan umumiy baza yo'q.
/// </summary>
public sealed partial class SyncService : ObservableObject
{
    /// <summary>Sinxron tsiklining eng uzun pauzasi.</summary>
    public static readonly TimeSpan LoopCheck = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan EmployeesDebounce = TimeSpan.FromSeconds(5);

    private readonly PayrollService _service;
    private readonly Func<Func<Task>, Task> _runDb;
    private readonly SyncPacer _pacer = new();
    private readonly RealtimeChannel _hub;
    private CancellationTokenSource? _loop;
    private DispatcherTimer? _employeesTimer;
    private readonly ServerSync _sync;
    private bool _syncAgain;

    /// <param name="runDb">Bazaga yozuvchi amallar shu orqali (bitta DbContext — ketma-ket).</param>
    public SyncService(PayrollService service, Func<Func<Task>, Task> runDb)
    {
        _service = service;
        _runDb = runDb;
        _sync = new ServerSync(service, runDb);
        _hub = new RealtimeChannel(log: m => Log.Warning("{Message}", m));
        // Hub hodisalari SignalR oqimida — UI oqimiga o'tkaziladi (Settings va holat shu yerda).
        _hub.Nudged += n => Dispatcher.UIThread.Post(() =>
        {
            // Bosqich 5: terminal holati / buyruqlar — sinxron emas, terminal ekrani o'zi qayta o'qiydi
            if (n.Topic is Oylik.Contracts.SyncTopic.Terminal or Oylik.Contracts.SyncTopic.Commands)
            {
                TerminalNudged?.Invoke(n.Topic);
                return;
            }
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

    /// <summary>Bosqich 4: real-time kanal holati.</summary>
    [ObservableProperty] private RealtimeState _realtime;

    /// <summary>Bosqich 5: serverdan terminal holati (<c>Terminal</c>) yoki buyruqlar (<c>Commands</c>) turtkisi — UI oqimida.</summary>
    public event Action<Oylik.Contracts.SyncTopic>? TerminalNudged;

    /// <summary>Bosqich 4: 🟢 real-time / 🟡 polling / 🔴 oflayn (server sozlanmagan — None).</summary>
    [ObservableProperty] private SyncIndicator _indicator;
    [ObservableProperty] private string _indicatorText = "";

    public bool IsRealtimeIndicator => Indicator == SyncIndicator.Realtime;
    public bool IsPollingIndicator => Indicator == SyncIndicator.Polling;
    public bool IsOfflineIndicator => Indicator == SyncIndicator.Offline;
    public bool IsConnectingIndicator => Indicator == SyncIndicator.Connecting;

    partial void OnIndicatorChanged(SyncIndicator value)
    {
        OnPropertyChanged(nameof(IsRealtimeIndicator));
        OnPropertyChanged(nameof(IsPollingIndicator));
        OnPropertyChanged(nameof(IsOfflineIndicator));
        OnPropertyChanged(nameof(IsConnectingIndicator));
    }

    /// <summary>#5: ishga tushgandan/Reset'dan keyin birinchi javob (muvaffaqiyat yoki xato) olindi — "ulanmoqda" tugadi.</summary>
    private bool _attempted;

    partial void OnRealtimeChanged(RealtimeState value) => UpdateStatus();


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

    /// <summary>#5: manzil va saqlangan kalit bor (ochilmasa ham) — UI ro'yxat/ulanish formasiga qaytmaydi.</summary>
    public bool HasServerSettings =>
        (_service.Settings.LocalServerUrl is { Length: > 0 } || _service.Settings.ServerUrl is { Length: > 0 })
        && _service.Settings.ApiKey is { Length: > 0 };

    /// <summary>#5: kalit saqlangan, lekin shu Windows foydalanuvchisi uni ocha olmaydi (DPAPI, boshqa user).</summary>
    public bool IsKeyForeign => HasServerSettings && ApiKey is null;

    /// <summary>"Sozlanmagan" o'rniga aniq sabab (kalit boshqa foydalanuvchiniki).</summary>
    public string NotConfiguredText => IsKeyForeign ? Strings.ApiKeyForeignUser : Strings.ServerNotConfigured;

    /// <summary>Testlar uchun: server bilan xotiradagi HttpClient orqali gaplashish.</summary>
    public HttpClient? Http { get; set; }

    private ServerConnection? _connection;
    private ServerDiscovery? _discovery;
    private bool _discoverySet;

    /// <summary>
    /// 6.1 LAN qidiruvi (5 daqiqalik cheklov shu obyektda — Reset()dan keyin ham saqlanadi). Testlarda (Http berilgan) —
    /// standart null: haqiqiy tarmoq skan qilinmaydi; test o'z soxta qidiruvini qo'yishi mumkin.
    /// </summary>
    public ServerDiscovery? Discovery
    {
        get => _discoverySet ? _discovery : Http is null ? _discovery ??= new ServerDiscovery() : null;
        set
        {
            _discovery = value;
            _discoverySet = true;
        }
    }

    /// <summary>6.1: qidiruv lokal serverni yangi manzilda topdi va saqlandi (Sozlamalar maydoni yangilansin) — UI oqimida.</summary>
    public event Action<string>? LocalServerUrlFound;

    /// <summary>Lokal → global tanlovi shu obyektda (yopishqoq; fon tekshiruvi); sozlama o'zgarsa — Reset().</summary>
    public ServerConnection? Connection => _connection ??= IsConfigured ? CreateConnection() : null;

    private ServerConnection CreateConnection()
    {
        var settings = _service.Settings;
        var connection = new ServerConnection(settings.LocalServerUrl, settings.ServerUrl, ApiKey, TimeProvider.System,
            Http is null ? null : _ => Http, new ServerConnectionOptions
            {
                KnownServerId = settings.ServerId,
                OnServerIdLearned = id => OnUiAsync(() => _runDb(() => _service.SaveServerIdAsync(id))),
                OnLocalUrlFound = url => OnUiAsync(async () =>
                {
                    await _runDb(() => _service.SaveLocalServerUrlAsync(url));
                    LocalServerUrlFound?.Invoke(url);
                }),
                Discovery = Discovery,
                Log = m => Log.Information("{Message}", m),
            });
        // Yo'l almashdi (yoki lokal manzil yangilandi) — holat va real-time hub tirik manzil bilan (keyingi sinxronda)
        connection.RouteChanged += _ => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(connection, _connection))
                return;
            UpdateStatus();
            _pacer.Now();
        });
        return connection;
    }

    private static Task OnUiAsync(Func<Task> action) =>
        Dispatcher.UIThread.CheckAccess() ? action() : Dispatcher.UIThread.InvokeAsync(action);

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
        _attempted = false; // ⚪ "ulanmoqda…" — birinchi sinxron darhol (pacer.Now)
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
        _connection?.Dispose();
        _connection = null;
        _ = _hub.DisposeAsync().AsTask();
    }

    /// <summary>Ulanish o'zgardi: xodimlar to'liq qayta jo'natiladi.</summary>
    public void Reset()
    {
        _connection?.Dispose(); // fon tekshiruvi taymeri to'xtaydi
        _connection = null;
        _sync.EmployeesDirty = true;
        IsConnected = false;
        LastError = null;
        _attempted = false;
        UpdateStatus();
        _pacer.Now(); // yangi manzil/kalit/polling sozlamasi — darhol sinxron va hub qayta ulanadi
    }

    /// <summary>
    /// Sinxron ketayotgan bo'lsa — o'sha sinxron tugashini kutadi (va undan keyin yana bir marta aylanadi). Darhol qaytsa
    /// edi, fon tsikli UI oqimida to'xtovsiz aylanib (pacer "vaqti keldi" bo'lib qoladi) dasturni qotirib qo'yardi (#4).
    /// </summary>
    public Task SyncNowAsync()
    {
        if (_inFlight is { IsCompleted: false } running)
        {
            _syncAgain = true;
            return running;
        }
        return _inFlight = SyncCoreAsync();
    }

    private Task? _inFlight;

    private async Task SyncCoreAsync()
    {
        var connection = Connection;
        if (connection is null)
        {
            IsConnected = false;
            await _hub.EnsureAsync(null, null, enabled: false);
            UpdateStatus();
            _pacer.Synced(_service.Settings, _hub.State);
            return;
        }

        try
        {
            do
            {
                _syncAgain = false;
                await connection.RunAsync(client => _sync.RunAsync(client));
                // Qayta aylanish — joriy ulanish bilan (sinxron paytida manzil saqlanib Reset() bo'lgan bo'lishi mumkin)
                if (_syncAgain && Connection is { } fresh)
                    connection = fresh;
            }
            while (_syncAgain);
            IsConnected = true;
            LastError = null;
            // Server javob berdi — real-time kanalni (yana) ochamiz yoki sozlamada o'chirilgan bo'lsa yopamiz.
            // (Testlarda — xotiradagi HttpClient — hub ochilmaydi: real-time agent/server testlarida tekshiriladi.)
            await _hub.EnsureAsync(connection.HubBaseUrl, connection.ApiKey, _service.Settings.RealtimeEnabled && Http is null);
        }
        catch (ServerIdentityException ex)
        {
            // 6.1: manzil boshqa serverga tegishli — kalit yuborilmadi; foydalanuvchi Sozlamalarda hal qiladi
            IsConnected = false;
            LastError = Strings.ServerAddressForeign(ex.Url);
            Log.Warning("Sinxronizatsiya: {Error}", ex.Message);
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
            _attempted = true;
            _pacer.Synced(_service.Settings, _hub.State);
            UpdateStatus();
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// #5: ⚪ ulanmoqda (birinchi javobgacha) → 🔴 xato / kalit ochilmaydi → 🟢/🟡 odatdagidek.
    /// </summary>
    public static SyncIndicator IndicatorOf(bool hasSettings, bool keyUsable, bool attempted, bool connected, RealtimeState realtime) =>
        !hasSettings ? SyncIndicator.None
        : !keyUsable ? SyncIndicator.Offline
        : !attempted ? SyncIndicator.Connecting
        : !connected ? SyncIndicator.Offline
        : SyncIndicators.Of(true, true, realtime);

    public void UpdateStatus()
    {
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(HasServerSettings));
        Indicator = IndicatorOf(HasServerSettings, IsConfigured, _attempted, IsConnected, Realtime);
        IndicatorText = Strings.SyncIndicatorText(Indicator);
        if (!IsConfigured)
        {
            StatusText = NotConfiguredText;
            return;
        }
        var last = _service.Settings.LastSyncAt;
        var device = _service.Devices.Where(d => d.IsActive && d.LastSeenAt is not null).MaxBy(d => d.LastSeenAt);
        OnPropertyChanged(nameof(Route));
        StatusText = Strings.ServerStatus(Route, last?.ToLocalTime(), device?.Name, device?.LastSeenAt?.ToLocalTime());
    }
}
