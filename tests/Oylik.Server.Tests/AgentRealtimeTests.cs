using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.Data.Sqlite;
using Oylik.Contracts;
using Oylik.Data;
using Oylik.Data.Agent;
using Oylik.Data.Sync;

namespace Oylik.Server.Tests;

/// <summary>
/// Bosqich 4: agent haqiqiy server huby bilan — sinxrondan keyin hub ochiladi (sekin xavfsizlik ritmi), boshqa joyda
/// qo'shilgan voqea turtkisi keyingi sinxronni ~1 s ga yaqinlashtiradi; real-time o'chiq — polling intervali.
/// </summary>
public sealed class AgentRealtimeTests : IAsyncLifetime
{
    private readonly TestServer _server = new();
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-realtime-tests-" + Guid.NewGuid().ToString("N"));
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _http = _server.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _server.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    /// <summary>Desktop bazasi: bitta xodim, serverda ro'yxatdan o'tgan. ApiKey va xodim Id qaytadi.</summary>
    private async Task<(AppPaths Paths, string ApiKey, Guid EmployeeId)> PrepareAsync(bool realtimeEnabled = true)
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        using var desktop = new PayrollService(paths, _server.Clock);
        await desktop.InitializeAsync(dailyBackup: false);
        var nodir = await desktop.CreateEmployeeAsync("Нодир", 6_000_000, null, null);
        var url = _http.BaseAddress!.ToString();
        var reg = await new ServerClient(url, null, _http).RegisterAsync("Korxona", TestServer.RegistrationKey, desktop.Settings.InstallationId);
        await desktop.SaveServerConnectionAsync(null, url, reg.ApiKey);
        await desktop.SaveSettingsAsync(s => s.RealtimeEnabled = realtimeEnabled);
        return (paths, reg.ApiKey, nodir.Id);
    }

    private AgentRunner Agent(AppPaths paths) => new(paths, _server.Clock, serverHttp: _ => _http,
        realtime: new RealtimeChannel(_ => _server.Server.CreateHandler(), HttpTransportType.LongPolling));

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(until, because);
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Nudge_brings_an_event_from_elsewhere_to_the_agent_within_a_second()
    {
        var (paths, apiKey, employeeId) = await PrepareAsync();
        using var agent = Agent(paths);

        (await agent.TickAsync()).Synced.Should().BeTrue();
        agent.Realtime.State.Should().Be(RealtimeState.Connected, "server javob berdi — hub ochiladi");
        agent.Status.Realtime.Should().Be(RealtimeState.Connected);
        (agent.Pacer.NextSyncAt - _server.Clock.GetUtcNow()).Should().Be(SyncPacer.SafetyInterval, "ulangan — faqat sekin xavfsizlik ritmi");

        // Boshqa joy (2-zavod/telefon) voqea qo'shdi → turtki → keyingi sinxron ~1 s da
        var other = _server.CreateClient();
        other.DefaultRequestHeaders.Add(Api.ApiKeyHeader, apiKey);
        var evt = new AttendanceEventDto(Guid.NewGuid(), employeeId, AttendanceType.In, _server.Clock.GetUtcNow(), null);
        (await other.PostAsJsonAsync(Api.Routes.Events, new[] { evt }, Api.Json)).EnsureSuccessStatusCode();
        await WaitUntilAsync(() => agent.Pacer.NextSyncAt <= _server.Clock.GetUtcNow() + SyncPacer.NudgeDebounce, "turtki kelishi kerak");

        agent.Pacer.IsDue.Should().BeFalse("debounce — ketma-ket turtkilar bitta sinxronga");
        _server.Clock.Advance(SyncPacer.NudgeDebounce);
        (await agent.TickAsync()).Synced.Should().BeTrue();
        agent.Service!.AttendanceEvents.Should().Contain(e => e.Id == evt.Id);
        (agent.Pacer.NextSyncAt - _server.Clock.GetUtcNow()).Should().Be(SyncPacer.SafetyInterval);
    }

    [Fact]
    public async Task Realtime_off_keeps_the_hub_closed_and_polls_on_the_interval()
    {
        var (paths, _, _) = await PrepareAsync(realtimeEnabled: false);
        using var agent = Agent(paths);

        (await agent.TickAsync()).Synced.Should().BeTrue();
        agent.Realtime.State.Should().Be(RealtimeState.Off);
        (agent.Pacer.NextSyncAt - _server.Clock.GetUtcNow()).Should().Be(TimeSpan.FromSeconds(Core.Domain.AppSettings.DefaultPollingSeconds));
    }
}
