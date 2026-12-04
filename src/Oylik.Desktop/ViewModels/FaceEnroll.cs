using System.IO;
using Oylik.Contracts;
using Oylik.Core.Domain;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Serilog;

namespace Oylik.Desktop.ViewModels;

/// <summary>
/// Yuz biriktirish oqimi (terminalda olish yoki bor rasmni yuklash). Xodimlar va Oylik ekranlaridan, hamda yangi xodim
/// qo'shilgandan keyin chaqiriladi. Bosqich 5: terminalga server → agent orqali (buyruq), desktop terminalga ulanmaydi.
/// </summary>
public static class FaceEnroll
{
    /// <summary>CaptureFace natijasini kutish: agent terminalda 60 s gacha kutadi + yetkazish.</summary>
    public static readonly TimeSpan CaptureWait = Api.CaptureFaceTimeout + Api.CommandPollInterval * 2;

    /// <summary>Boshqa buyruqlar (yuklash, o'chirish) natijasini kutish.</summary>
    public static readonly TimeSpan CommandWait = Api.CaptureFaceTimeout;

    /// <summary>Xodimga yuz qo'shish usulini so'raydi va bajaradi. Terminal (agent) yo'q bo'lsa — ogohlantiradi.</summary>
    public static async Task RunAsync(MainWindowViewModel main, Employee emp)
    {
        if (!main.Demand(Access.Faces))
            return;
        if (!main.Terminal.IsEnabled)
        {
            main.ShowError(Strings.TerminalNone);
            return;
        }
        var choice = await main.Dialogs.ChooseAsync(
            Strings.TerminalFaceTitle, Strings.TerminalFacePrompt(emp.FullName),
            Strings.TerminalFaceCapture, Strings.TerminalFaceUpload);
        if (choice == 0)
            await CaptureAsync(main, emp);
        else if (choice == 1)
            await UploadAsync(main, emp);
    }

    /// <summary>
    /// Buyruq qaysi terminal(lar)ga: bitta bo'lsa — tanlovsiz (null = istalgan agent). Bir nechta bo'lsa — so'raydi;
    /// <paramref name="allowAll"/> bo'lsa «Hammasiga» ham (har agentga alohida buyruq). Bekor — bo'sh ro'yxat.
    /// </summary>
    public static async Task<IReadOnlyList<Guid?>> ChooseTargetsAsync(MainWindowViewModel main, bool allowAll)
    {
        var terminals = main.Terminal.Statuses.Where(s => s.AgentId is not null).ToList();
        if (terminals.Count <= 1)
            return [null];
        var options = terminals.Select(t => t.AgentName).ToList();
        if (allowAll)
            options.Add(Strings.TerminalAllTerminals);
        var pick = await main.Dialogs.ChooseAsync(Strings.TerminalChooseTitle, Strings.TerminalChoosePrompt, [.. options]);
        if (pick < 0)
            return [];
        return pick < terminals.Count ? [terminals[pick].AgentId] : terminals.Select(t => t.AgentId).ToList();
    }

    /// <summary>Terminal kamerasida yuzni oladi (agent orqali): xodim kameraga qarab tursin; olingan rasm ko'rsatiladi.</summary>
    private static async Task CaptureAsync(MainWindowViewModel main, Employee emp)
    {
        var targets = await ChooseTargetsAsync(main, allowAll: false);
        if (targets.Count == 0 || !await main.Dialogs.ConfirmAsync(Strings.TerminalFaceLookAtCamera))
            return;
        try
        {
            await EnsureOnServerAsync(main);
            main.StatusMessage = Strings.TerminalFaceWaiting;
            var done = await main.Terminal.RunAsync(new(TerminalCommandType.CaptureFace, emp.Id, TargetAgentId: targets[0]), CaptureWait);
            main.StatusMessage = null;
            main.Terminal.MarkFaced(emp.TabelNo);
            if (done.ResultBase64 is { } jpeg)
                await main.Dialogs.ShowImageAsync(Strings.TerminalFaceCaptured(emp.FullName), Convert.FromBase64String(jpeg));
            else
                await main.Dialogs.MessageAsync(Strings.FaceTerminal, Strings.TerminalFaceUploaded);
        }
        catch (Exception ex)
        {
            main.StatusMessage = null;
            Log.Warning("Terminalda yuz olishda xato (TabelNo {Tabel}): {Error}", emp.TabelNo, ex.Message);
            main.ShowError(ex.Message);
        }
    }

    /// <summary>Bor rasmdan yuzni yuklaydi (kichraytirib/siqib) — har terminalga (bir nechta bo'lsa hammasiga).</summary>
    private static async Task UploadAsync(MainWindowViewModel main, Employee emp)
    {
        var path = await main.Dialogs.PickImageAsync();
        if (path is null)
            return;
        try
        {
            var raw = await File.ReadAllBytesAsync(path);
            var jpeg = await Task.Run(() => FacePhoto.Prepare(raw)); // kichraytirish/siqish — UI oqimidan tashqarida
            await EnsureOnServerAsync(main);
            await SendToAllAsync(main, id => new(TerminalCommandType.UploadFace, emp.Id, Convert.ToBase64String(jpeg), id));
            main.Terminal.MarkFaced(emp.TabelNo);
            await main.Dialogs.MessageAsync(Strings.FaceTerminal, Strings.TerminalFaceUploaded);
        }
        catch (Exception ex)
        {
            Log.Warning("Terminalga yuz yuklashda xato (TabelNo {Tabel}): {Error}", emp.TabelNo, ex.Message);
            main.ShowError(ex.Message);
        }
    }

    /// <summary>Xodim o'chirilganda — har terminaldan o'chirish (best-effort, kutmaydi).</summary>
    public static async Task DeleteFromTerminalsAsync(MainWindowViewModel main, Guid employeeId)
    {
        if (!main.Terminal.IsEnabled || main.Sync.Connection is null)
            return;
        try
        {
            foreach (var target in Targets(main))
                await main.Terminal.SendAsync(new(TerminalCommandType.DeleteUser, employeeId, TargetAgentId: target));
        }
        catch (Exception ex)
        {
            Log.Warning("Terminaldan o'chirish buyrug'i yuborilmadi: {Error}", ex.Message);
        }
    }

    /// <summary>Har terminal (agent) — bitta bo'lsa null (istalgan).</summary>
    private static IEnumerable<Guid?> Targets(MainWindowViewModel main) =>
        main.Terminal.HasManyTerminals ? main.Terminal.Statuses.Where(s => s.AgentId is not null).Select(s => s.AgentId) : [null];

    private static async Task SendToAllAsync(MainWindowViewModel main, Func<Guid?, CreateTerminalCommandRequest> make)
    {
        var running = Targets(main).Select(t => main.Terminal.RunAsync(make(t), CommandWait)).ToList();
        await Task.WhenAll(running);
    }

    /// <summary>Server xodimni bilishi kerak (yangi qo'shilgan bo'lsa — avval sinxron).</summary>
    private static Task EnsureOnServerAsync(MainWindowViewModel main) =>
        main.Sync.Connection is null ? throw new InvalidOperationException(Strings.TerminalNoServer) : main.Sync.SyncNowAsync();
}
