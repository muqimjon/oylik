using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Oylik.Data;
using Oylik.Data.Agent;
using Serilog;

namespace Oylik.Agent;

// Oylik.Agent — fon jarayoni (Bosqich 5 zanjir): Server ↔ Agent ↔ Terminal. O'z bazasi <home>\agent.db; desktop bazasiga tegilmaydi.
// Ishga tushirish: Oylik.Agent.exe [--home <papka>] [--no-tray] [--snapshot <papka>]   (papka berilmasa: OYLIK_HOME, bo'lmasa %LOCALAPPDATA%\Oylik)
// --snapshot: Sozlamalar oynasini 3 tilda PNG ga chizadi va chiqadi (UI tekshiruvi; OYLIK_HOME/--home bilan ishlating).
// Ikki rejim (docs/agent.md):
//  - Windows service (session 0, UI yo'q) — headless, holat faqat logda va desktopdagi «fon xizmati orqali» yozuvida.
//  - Startup / foydalanuvchi sessiyasi — xuddi shu worker + tizim tray ikonasi (Avalonia, asosiy oynasiz).
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var paths = AgentArgs.HomeOf(args) is { } home ? new AppPaths(home) : AppPaths.Default;
        paths.EnsureCreated();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(paths.Logs, "agent-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();

        try
        {
            // Terminalni faqat bitta jarayon so'raydi: shu baza uchun agent allaqachon ishlayotgan bo'lsa — chiqamiz.
            using var agentLock = AgentLock.TryAcquire(paths);
            if (agentLock is null)
            {
                Log.Warning("Shu baza uchun boshqa agent ishlayapti ({Db}) — chiqildi", paths.Database);
                return 0;
            }

            var tray = AgentArgs.WantsTray(args) && Environment.UserInteractive && !WindowsServiceHelpers.IsWindowsService();
            Log.Information("Oylik.Agent ishga tushdi: {Db} ({Lock}), rejim: {Mode}", AgentStore.PathOf(paths), agentLock.Name, tray ? "tray" : "headless");

            var feed = new AgentStatusFeed();
            using var store = new AgentStore(paths); // Bosqich 5: agentning o'z bazasi (agent.db) — worker va tray oynasi bitta nusxa
            var builder = Host.CreateApplicationBuilder(args);
            builder.Services.AddWindowsService(o => o.ServiceName = AgentArgs.ServiceName);
            builder.Logging.ClearProviders();
            builder.Logging.AddSerilog(Log.Logger);
            builder.Services.AddSingleton(paths);
            builder.Services.AddSingleton(feed);
            builder.Services.AddSingleton(store);
            builder.Services.AddHostedService<AgentWorker>();
            using var host = builder.Build();

            if (tray)
                RunWithTray(host, paths, store, feed, args);
            else
                host.Run();

            Log.Information("Oylik.Agent to'xtadi");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Oylik.Agent yiqildi");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>Worker fon oqimlarida ishlaydi; asosiy (STA) oqimda — Avalonia tray. «Chiqish» yoki host to'xtashi ikkalasini yopadi.</summary>
    private static void RunWithTray(IHost host, AppPaths paths, AgentStore store, AgentStatusFeed feed, string[] args)
    {
        host.Start();
        try
        {
            AppBuilder.Configure(() => new TrayApp(paths, store, feed, host.Services.GetRequiredService<IHostApplicationLifetime>()))
                .UsePlatformDetect()
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception ex)
        {
            // Tray ochilmadi (masalan, grafik sessiya yo'q) — agent baribir headless ishlayveradi.
            Log.Error(ex, "Tray ikonasini ochib bo'lmadi — headless rejimda davom etiladi");
            host.WaitForShutdown();
            return;
        }
        host.StopAsync().GetAwaiter().GetResult();
    }
}
