using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oylik.Contracts;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Serilog;

namespace Oylik.Desktop.ViewModels;

/// <summary>Terminal kartochkasidagi bitta terminal (agent) qatori.</summary>
public sealed record TerminalRow(string Title, string Details, string Reported, bool Online, string? Error);

/// <summary>Oxirgi buyruqlar ro'yxatidagi qator.</summary>
public sealed record TerminalCommandRow(string Time, string Name, string Status, string? Error);

/// <summary>
/// Bosqich 5 (reja-zanjir C): «Yuz terminali» — desktop terminalga ulanmaydi. Holat — agent serverga yozgani (GET status,
/// Nudge(Terminal) bilan yangilanadi); tugmalar — server orqali buyruq (PushAll, SetMode, WipeUsers). Faqat Admin (Sozlamalar).
/// </summary>
public sealed partial class SettingsViewModel
{
    [ObservableProperty] private bool _terminalRequireConfirm;
    [ObservableProperty] private bool _terminalBusy;
    [ObservableProperty] private string? _terminalMessage;

    public TerminalService Terminal => Main.Terminal;

    public ObservableCollection<TerminalRow> TerminalRows { get; } = [];
    public ObservableCollection<TerminalCommandRow> TerminalCommands { get; } = [];
    public bool HasTerminalCommands => TerminalCommands.Count > 0;

    private bool _terminalHooked;

    /// <summary>Foydalanuvchi checkbox'ni o'zgartirgan, hali qo'llamagan — agent holati uni qaytarib yubormasin.</summary>
    private bool _terminalModeEdited;
    private bool _terminalModeSyncing;

    partial void OnTerminalRequireConfirmChanged(bool value)
    {
        if (!_terminalModeSyncing)
            _terminalModeEdited = true;
    }

    /// <summary>
    /// Terminal joriy rejimi (agent yozgan <see cref="TerminalStatusDto.RequireConfirm"/>): birinchi ma'lum qiymat; hammasi
    /// null (noma'lum) — o'chiq. Foydalanuvchi o'zgartirib qo'llamagan bo'lsa — tegilmaydi.
    /// </summary>
    public static bool ModeOf(IEnumerable<TerminalStatusDto> statuses) =>
        statuses.Select(s => s.RequireConfirm).FirstOrDefault(m => m is not null) ?? false;

    private void SyncTerminalMode()
    {
        if (_terminalModeEdited)
            return;
        _terminalModeSyncing = true;
        TerminalRequireConfirm = ModeOf(Terminal.Statuses);
        _terminalModeSyncing = false;
    }

    private void LoadTerminal()
    {
        if (!_terminalHooked)
        {
            _terminalHooked = true;
            Terminal.Changed += (_, _) => BuildTerminalRows();
            Main.Sync.TerminalNudged += topic =>
            {
                if (topic == SyncTopic.Commands)
                    _ = LoadTerminalCommandsAsync();
            };
        }
        _terminalModeEdited = false;
        BuildTerminalRows();
        _ = Terminal.RefreshAsync();
        _ = LoadTerminalCommandsAsync();
    }

    private void BuildTerminalRows()
    {
        SyncTerminalMode();
        TerminalRows.Clear();
        foreach (var s in Terminal.Statuses)
        {
            var title = new StringBuilder(s.AgentName);
            if (!string.IsNullOrWhiteSpace(s.Model))
                title.Append(" · ").Append(s.Model);
            title.Append(" — ").Append(s.Online ? Strings.TerminalOnline : Strings.TerminalOffline);
            var details = Strings.TerminalUsers(s.UserCount, s.FacedTabels.Count)
                          + (string.IsNullOrWhiteSpace(s.Address) ? "" : " · " + s.Address);
            var reported = s.ReportedAt is { } at ? Strings.TerminalReported(at.ToLocalTime()) : "";
            TerminalRows.Add(new TerminalRow(title.ToString(), details, reported, s.Online, string.IsNullOrWhiteSpace(s.Error) ? null : s.Error));
        }
    }

    /// <summary>Oxirgi buyruqlar (server saqlaydigan oxirgi 50 ta, yangisi tepada).</summary>
    public async Task LoadTerminalCommandsAsync()
    {
        if (Main.Sync.Connection is not { } connection)
            return;
        try
        {
            var list = await connection.RunAsync(c => c.GetCommandsAsync());
            TerminalCommands.Clear();
            foreach (var c in list.OrderByDescending(c => c.CreatedAt).Take(10))
                TerminalCommands.Add(new TerminalCommandRow(
                    c.CreatedAt.ToLocalTime().ToString("dd.MM HH:mm"), Strings.TerminalCommandName(c.Type),
                    Strings.TerminalCommandStatusName(c.Status), c.Error));
            OnPropertyChanged(nameof(HasTerminalCommands));
        }
        catch (Exception ex)
        {
            Log.Warning("Terminal buyruqlarini o'qib bo'lmadi: {Error}", ex.Message);
        }
    }

    /// <summary>Tanlangan terminal(lar)ga buyruq yuboradi — natijani kutmaydi (ro'yxatda ko'rinadi).</summary>
    private async Task SendTerminalAsync(Func<Guid?, CreateTerminalCommandRequest> make, bool allowAll)
    {
        TerminalMessage = null;
        if (!Main.Demand(Access.Settings))
            return;
        if (!Terminal.IsEnabled)
        {
            TerminalMessage = Strings.TerminalNone;
            return;
        }
        var targets = await FaceEnroll.ChooseTargetsAsync(Main, allowAll);
        if (targets.Count == 0)
            return;
        TerminalBusy = true;
        try
        {
            foreach (var target in targets)
                await Terminal.SendAsync(make(target));
            TerminalMessage = Strings.TerminalCommandSent;
            await LoadTerminalCommandsAsync();
        }
        catch (Exception ex)
        {
            TerminalMessage = ex.Message;
        }
        finally
        {
            TerminalBusy = false;
        }
    }

    /// <summary>Hamma xodim (ID+ism) va serverdagi yuzlar terminalga qayta yoziladi.</summary>
    [RelayCommand]
    private Task PushAllTerminal() => SendTerminalAsync(id => new(TerminalCommandType.PushAll, TargetAgentId: id), allowAll: true);

    /// <summary>Kelish/Ketish rejimi: true — xodim ekranda tanlaydi.</summary>
    [RelayCommand]
    private Task ApplyTerminalMode()
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(TerminalRequireConfirm ? "true" : "false"));
        _terminalModeEdited = false; // qo'llandi — endi agent holatini ko'rsatamiz
        return SendTerminalAsync(id => new(TerminalCommandType.SetMode, PayloadBase64: payload, TargetAgentId: id), allowAll: true);
    }

    /// <summary>Terminaldagi barcha xodim va yuzlarni o'chirish — Admin, tasdiq bilan.</summary>
    [RelayCommand]
    private async Task WipeTerminal()
    {
        if (!Main.Demand(Access.Settings) || !await Main.Dialogs.ConfirmAsync(Strings.TerminalWipeConfirm))
            return;
        await SendTerminalAsync(id => new(TerminalCommandType.WipeUsers, TargetAgentId: id), allowAll: false);
    }

    [RelayCommand]
    private async Task RefreshTerminal()
    {
        await Terminal.RefreshAsync();
        await LoadTerminalCommandsAsync();
    }
}
