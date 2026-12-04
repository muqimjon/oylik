using CommunityToolkit.Mvvm.ComponentModel;
using Oylik.Contracts;
using Oylik.Data.Sync;
using Serilog;

namespace Oylik.Desktop.Services;

/// <summary>
/// Bosqich 5 (reja-zanjir C): desktop terminalga TO'G'RIDAN-TO'G'RI ulanmaydi. Terminal holatini agent serverga yozadi
/// (<see cref="Statuses"/>, Nudge(Terminal) bilan yangilanadi); yuz olish/yuklash/o'chirish va boshqa amallar — server
/// orqali buyruq (<see cref="SendAsync"/>), agent bajaradi, natija Nudge(Commands) yoki davriy so'rov bilan keladi.
/// </summary>
public sealed partial class TerminalService : ObservableObject
{
    private readonly Func<ServerConnection?> _connection;
    private TaskCompletionSource _commandsNudge = NewSignal();

    public TerminalService(SyncService sync) : this(() => sync.Connection)
    {
        sync.TerminalNudged += topic =>
        {
            if (topic == SyncTopic.Terminal)
                _ = RefreshAsync();
            else
                Interlocked.Exchange(ref _commandsNudge, NewSignal()).TrySetResult();
        };
        sync.Synced += (_, _) => { if (!_refreshedOnce) _ = RefreshAsync(); }; // server sozlangach birinchi marta
    }

    /// <summary>Testlar uchun: ulanish manbai to'g'ridan-to'g'ri.</summary>
    public TerminalService(Func<ServerConnection?> connection) => _connection = connection;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Buyruq natijasini kutishda davriy tekshiruv (Nudge kelmasa ham).</summary>
    public TimeSpan PollInterval { get; init; } = Api.CommandPollInterval;

    private bool _refreshedOnce;

    /// <summary>Har agent (terminal) holati; ko'p-zavodda bir nechta. Bo'sh — agent hali yozmagan / server yo'q.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnabled), nameof(HasManyTerminals), nameof(IsConnected), nameof(StatusText))]
    private IReadOnlyList<TerminalStatusDto> _statuses = [];

    /// <summary>Kamida bitta terminal (agent) bor — yuz tugmalari ko'rinadi.</summary>
    public bool IsEnabled => Statuses.Count > 0;

    /// <summary>Bir nechta terminal — buyruq uchun terminal tanlanadi.</summary>
    public bool HasManyTerminals => Statuses.Count > 1;

    /// <summary>Hammasi onlayn.</summary>
    public bool IsConnected => Statuses.Count > 0 && Statuses.All(s => s.Online);

    public string StatusText => Resources.Strings.TerminalSummary(Statuses.Count, Statuses.Count(s => s.Online));

    /// <summary>Biror terminalda yuzi bor tabel raqamlari (xodimlar ro'yxatidagi belgi).</summary>
    public IReadOnlySet<int> FacedTabels { get; private set; } = new HashSet<int>();

    /// <summary>Holat o'zgardi (ekranlar yuz belgisini qayta chizsin).</summary>
    public event EventHandler? Changed;

    /// <summary>Serverdan holatni o'qiydi. Xato — jim (oldingi holat qoladi).</summary>
    public async Task RefreshAsync()
    {
        if (_connection() is not { } connection)
            return;
        try
        {
            var list = await connection.RunAsync(c => c.GetTerminalStatusAsync());
            _refreshedOnce = true;
            Apply(list);
        }
        catch (Exception ex)
        {
            Log.Warning("Terminal holatini o'qib bo'lmadi: {Error}", ex.Message);
        }
    }

    /// <summary>Holatni qo'llash (UI oqimida chaqiriladi; testlar ham).</summary>
    public void Apply(IReadOnlyList<TerminalStatusDto> list)
    {
        Statuses = list;
        FacedTabels = list.SelectMany(s => s.FacedTabels).ToHashSet();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Yuz qo'yilgani (buyruq bajarilgach) — agent keyingi holatini kutmay belgini ko'rsatish.</summary>
    public void MarkFaced(int tabel)
    {
        if (tabel <= 0 || FacedTabels.Contains(tabel))
            return;
        FacedTabels = FacedTabels.Append(tabel).ToHashSet();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Buyruq beradi (Pending). Server sozlanmagan bo'lsa — <see cref="InvalidOperationException"/>.</summary>
    public Task<TerminalCommandDto> SendAsync(CreateTerminalCommandRequest request, CancellationToken ct = default) =>
        (_connection() ?? throw new InvalidOperationException(Resources.Strings.TerminalNoServer))
            .RunAsync(c => c.CreateCommandAsync(request, ct), ct);

    /// <summary>
    /// Buyruq tugashini kutadi (Done/Failed). Nudge(Commands) yoki <see cref="PollInterval"/> da tekshiradi.
    /// <paramref name="timeout"/> o'tsa — oxirgi ko'rilgan holat (Pending/Running) qaytadi.
    /// </summary>
    public async Task<TerminalCommandDto> WaitAsync(TerminalCommandDto command, TimeSpan timeout, CancellationToken ct = default)
    {
        var connection = _connection() ?? throw new InvalidOperationException(Resources.Strings.TerminalNoServer);
        var deadline = DateTime.UtcNow + timeout;
        var last = command;
        while (!IsFinished(last))
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
                break;
            var nudge = _commandsNudge.Task;
            await Task.WhenAny(nudge, Task.Delay(left < PollInterval ? left : PollInterval, ct));
            ct.ThrowIfCancellationRequested();
            var since = command.UpdatedAt ?? command.CreatedAt;
            var changed = await connection.RunAsync(c => c.GetCommandsAsync(since, ct), ct);
            if (changed.FirstOrDefault(c => c.Id == command.Id) is { } fresh)
                last = fresh;
        }
        return last;
    }

    public static bool IsFinished(TerminalCommandDto c) => c.Status is TerminalCommandStatus.Done or TerminalCommandStatus.Failed;

    /// <summary>Yuborish va kutish; tugamasa — vaqt tugadi xatosi, Failed — agent xatosi (matn bilan).</summary>
    public async Task<TerminalCommandDto> RunAsync(CreateTerminalCommandRequest request, TimeSpan timeout, CancellationToken ct = default)
    {
        var result = await WaitAsync(await SendAsync(request, ct), timeout, ct);
        return result.Status switch
        {
            TerminalCommandStatus.Done => result,
            TerminalCommandStatus.Failed => throw new TerminalCommandException(result.Error ?? Resources.Strings.TerminalCommandFailed),
            _ => throw new TerminalCommandException(Resources.Strings.TerminalCommandTimeout),
        };
    }
}

public sealed class TerminalCommandException(string message) : Exception(message);
