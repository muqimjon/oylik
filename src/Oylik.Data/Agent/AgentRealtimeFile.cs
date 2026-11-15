using Oylik.Data.Sync;

namespace Oylik.Data.Agent;

/// <summary>
/// Bosqich 4: agentning real-time (SignalR) holati desktopga — agent hub'ni ochadi, desktop esa (agent rejimida) holatni
/// ko'rsatadi. Boshqa jarayon bo'lgani uchun kichik matn fayl (faqat holat nomi; kalit/ism yo'q). Agent ishlamasa —
/// desktop uni o'qimaydi (AgentLock bo'yicha), shuning uchun eskirgan fayl zarar qilmaydi.
/// </summary>
public static class AgentRealtimeFile
{
    public static string PathOf(AppPaths paths) => Path.Combine(paths.Root, "agent-realtime.txt");

    /// <summary>Best-effort: yozib bo'lmasa — jim (holat ko'rsatkichi uchun xolos).</summary>
    public static void Write(AppPaths paths, RealtimeState state)
    {
        try
        {
            var path = PathOf(paths);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, state.ToString());
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static RealtimeState Read(AppPaths paths)
    {
        try
        {
            return Enum.TryParse<RealtimeState>(File.ReadAllText(PathOf(paths)).Trim(), out var s) ? s : RealtimeState.Off;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RealtimeState.Off;
        }
    }
}
