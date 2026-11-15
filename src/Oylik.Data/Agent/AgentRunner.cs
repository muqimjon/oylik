using System.Text;
using Oylik.Data.Sync;
using Oylik.Data.Terminal;

namespace Oylik.Data.Agent;

/// <summary>Agent sikli sozlamalari.</summary>
public sealed record AgentOptions
{
    /// <summary>Terminal poll va bazadan yangilash oralig'i.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Shuncha vaqtda bir xotiradagi nusxa to'liq qayta yuklanadi (jadval/biriktirishlar va h.k. o'zgarishlari).</summary>
    public TimeSpan ReloadInterval { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>Bitta tick natijasi (log va testlar uchun).</summary>
public sealed record AgentTickResult(TerminalPollResult Terminal, bool Synced, string? TerminalError, string? SyncError, StoreChanges Store);

/// <summary>
/// Bosqich 2: fon agentining UI'siz sikli (<c>Oylik.Agent</c> faqat host). Har tick: boshqa jarayon (desktop) yozganini
/// bazadan olish → terminal poll (<see cref="TerminalPoller"/>) → vaqti kelganda server sinxronizatsiyasi (<see cref="ServerSync"/>).
/// Bosqich 4: qachon — <see cref="SyncPacer"/> (sozlamadagi polling + SignalR turtkisi, <see cref="RealtimeChannel"/>);
/// turtki kelsa tick pauzasi uziladi va ~1 s ichida sinxron qilinadi. Davomatdan boshqa narsaga (Oylik qatorlari) tegmaydi — <see cref="PayrollService.AttendanceOnly"/>.
/// Xatolar tick'ni yiqitmaydi — keyingi tick'da qayta uriniladi.
/// </summary>
public sealed class AgentRunner(
    AppPaths paths,
    TimeProvider? clock = null,
    AgentOptions? options = null,
    Func<PayrollService, TerminalPoller>? pollerFactory = null,
    Func<string, HttpClient?>? serverHttp = null,
    Action<string>? log = null,
    RealtimeChannel? realtime = null) : IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly AgentOptions _options = options ?? new AgentOptions();
    private readonly Action<string> _log = log ?? (_ => { });
    private readonly RealtimeChannel _realtime = realtime ?? new RealtimeChannel(log: log);
    private readonly SyncPacer _pacer = new(clock);
    private bool _realtimeHooked;
    private long _lastEventSeq;

    private PayrollService? _service;
    private TerminalPoller? _poller;
    private ServerSync? _sync;
    private ServerConnection? _connection;
    private string? _connectionKey;
    private string? _employeesSignature;
    private DateTimeOffset _loadedAt;
    private DateTimeOffset? _lastPollAt;
    private string? _syncError;
    private AgentStatus _status = AgentStatus.Initial;

    public AgentOptions Options => _options;

    /// <summary>Keyingi server sinxroni qachon (testlar/diagnostika).</summary>
    public SyncPacer Pacer => _pacer;

    public RealtimeChannel Realtime => _realtime;

    /// <summary>Oxirgi tick holati (o'zgarmas; istalgan oqimdan o'qiladi).</summary>
    public AgentStatus Status => Volatile.Read(ref _status);

    /// <summary>Har tick'dan keyin (agent oqimida) — tray shu orqali yangilanadi.</summary>
    public event Action<AgentStatus>? StatusChanged;

    /// <summary>Joriy xotiradagi servis (testlar uchun).</summary>
    public PayrollService? Service => _service;

    /// <summary>Bazani ochadi (migratsiya, WAL) — agent rejimida.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        paths.EnsureCreated();
        _service?.Dispose();
        var service = new PayrollService(paths, _clock, attendanceOnly: true);
        await service.InitializeAsync(dailyBackup: false);
        _service = service;
        _poller = pollerFactory?.Invoke(service) ?? new TerminalPoller(service, clock: _clock, log: _log);
        _sync = new ServerSync(service)
        {
            // Bosqich 3: boshqa zavoddan kelgan xodim shu zavod terminaliga ham yoziladi (best-effort).
            EmployeesPulled = async pulled =>
            {
                try
                {
                    await _poller!.PushEmployeesAsync(pulled.ForTerminal);
                }
                catch (Exception ex)
                {
                    _log($"Serverdan kelgan xodimlarni terminalga yozib bo'lmadi: {ex.Message}");
                }
            },
        };
        _employeesSignature = null; // yangi ServerSync — xodimlar baribir bir marta jo'natiladi
        Interlocked.Exchange(ref _lastEventSeq, service.Settings.LastEventSeq);
        HookRealtime();
        _loadedAt = _clock.GetUtcNow();
        ct.ThrowIfCancellationRequested();
    }

    private void HookRealtime()
    {
        if (_realtimeHooked)
            return;
        _realtimeHooked = true;
        _realtime.Nudged += n =>
        {
            if (SyncPacer.Wants(n, Interlocked.Read(ref _lastEventSeq)))
                _pacer.Nudge();
        };
        AgentRealtimeFile.Write(paths, _realtime.State);
        _realtime.StateChanged += (from, to) =>
        {
            AgentRealtimeFile.Write(paths, to); // desktop (agent rejimida) holat ko'rsatkichi uchun
            if (_service?.Settings is { } s)
                _pacer.StateChanged(s, from, to);
        };
    }

    /// <summary>Bitta tick. Tarmoq/terminal xatolari natijada qaytadi (otilmaydi).</summary>
    public async Task<AgentTickResult> TickAsync(CancellationToken ct = default)
    {
        if (_service is null || _clock.GetUtcNow() - _loadedAt >= _options.ReloadInterval)
            await InitializeAsync(ct);
        var service = _service!;

        var store = await service.RefreshFromStoreAsync(ct);
        if (store.Settings)
            _pacer.Now(); // desktop sozlamani o'zgartirgan bo'lishi mumkin (server manzili, polling, real-time)

        TerminalPollResult terminal = TerminalPollResult.Offline;
        string? terminalError = null;
        try
        {
            terminal = await _poller!.PollAsync(ct: ct);
        }
        catch (Exception ex) when (ex is TerminalException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            terminalError = ex.Message;
        }

        var synced = false;
        string? syncError = null;
        if (_pacer.IsDue)
        {
            (synced, syncError) = await SyncAsync(service, ct);
            _syncError = syncError;
            _pacer.Synced(service.Settings, _realtime.State);
        }
        if (terminal.Connected)
            _lastPollAt = _clock.GetUtcNow();
        PublishStatus(service, terminal.Connected, terminalError);
        return new AgentTickResult(terminal, synced, terminalError, syncError, store);
    }

    private void PublishStatus(PayrollService service, bool terminalConnected, string? terminalError)
    {
        var s = service.Settings;
        var zone = service.LocalZone;
        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var status = new AgentStatus
        {
            Language = s.Language,
            TerminalEnabled = s.TerminalEnabled,
            TerminalConnected = terminalConnected,
            LastPollAt = _lastPollAt,
            TerminalError = terminalError,
            TodayEvents = service.AttendanceEvents.Count(e =>
                !e.IsVoided && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.OccurredAt, zone).DateTime) == today),
            ServerConfigured = (s.LocalServerUrl is { Length: > 0 } || s.ServerUrl is { Length: > 0 }) && s.ApiKey is { Length: > 0 },
            LastSyncAt = s.LastSyncAt,
            SyncError = _syncError,
            Realtime = _realtime.State,
            UpdatedAt = now,
        };
        Volatile.Write(ref _status, status);
        StatusChanged?.Invoke(status);
    }

    private async Task<(bool Synced, string? Error)> SyncAsync(PayrollService service, CancellationToken ct)
    {
        var s = service.Settings;
        var apiKey = SecretProtector.Unprotect(s.ApiKey);
        if ((s.LocalServerUrl is not { Length: > 0 } && s.ServerUrl is not { Length: > 0 }) || apiKey is null)
        {
            await _realtime.EnsureAsync(null, null, enabled: false, ct);
            return (false, null); // server sozlanmagan — faqat lokal yig'iladi
        }

        // Manzil/kalit o'zgarsa — yangi ulanish va xodimlar to'liq qayta jo'natiladi.
        var key = $"{s.LocalServerUrl}|{s.ServerUrl}|{s.ApiKey}";
        if (_connection is null || _connectionKey != key)
        {
            _connection = new ServerConnection(s.LocalServerUrl, s.ServerUrl, apiKey, _clock, serverHttp);
            _connectionKey = key;
            _employeesSignature = null;
        }

        // Xodimlar faqat o'zgarganda (desktop qo'shgan/tahrirlagan) — imzo bo'yicha.
        var signature = EmployeesSignature(service);
        if (signature != _employeesSignature)
            _sync!.EmployeesDirty = true;
        try
        {
            await _connection.RunAsync(client => _sync!.RunAsync(client), ct);
            _employeesSignature = signature;
            Interlocked.Exchange(ref _lastEventSeq, s.LastEventSeq);
            // Server javob berdi — real-time kanalni (yana) ochamiz yoki sozlamada o'chirilgan bo'lsa yopamiz.
            await _realtime.EnsureAsync(_connection.HubBaseUrl, apiKey, s.RealtimeEnabled, ct);
            return (true, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ServerException or System.Text.Json.JsonException
                                   && !ct.IsCancellationRequested)
        {
            return (false, ex.Message);
        }
    }

    private static string EmployeesSignature(PayrollService service)
    {
        var sb = new StringBuilder();
        foreach (var e in service.Employees.OrderBy(e => e.Id))
            sb.Append(e.Id).Append('|').Append(e.FullName).Append('|').Append(e.Note).Append('|').Append(e.IsActive)
              .Append('|').Append(e.TabelNo).Append('|').Append(service.MaxShiftMinutesFor(e)).Append(';');
        return sb.ToString();
    }

    /// <summary>To'xtatilguncha sikl: tick → pauza. Kutilmagan xato log qilinadi va servis qayta ochiladi.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var failed = false;
            try
            {
                var r = await TickAsync(ct);
                if (r.TerminalError is not null)
                    _log($"Terminal: {r.TerminalError}");
                if (r.SyncError is not null)
                    _log($"Server: {r.SyncError}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"Agent tick xatosi: {ex}");
                _service?.Dispose();
                _service = null; // keyingi tick bazani qayta ochadi
                failed = true;
            }
            try
            {
                // Odatda keyingi terminal poll'gacha; server turtkisi kelsa — erta uyg'onadi (sinxron vaqti yaqinlashdi).
                if (failed)
                    await Task.Delay(_options.PollInterval, _clock, ct);
                else
                    await _pacer.WaitAsync(_options.PollInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        _realtime.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        _service?.Dispose();
    }
}
