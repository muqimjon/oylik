using Oylik.Contracts;
using Oylik.Mobile.Logic;
using Oylik.Mobile.Logic.Data;
using Oylik.Mobile.Logic.Sync;
using static Oylik.Mobile.Tests.TestClock;

namespace Oylik.Mobile.Tests;

/// <summary>
/// 2026-11-29 mijoz kuzatuvlari: QR'dagi LAN manzil (localhost — e'tiborsiz), LAN → global fallback va holat matni
/// («LAN» / «Internet» / «ulanmoqda…»), ilova qayta ochilganda saqlangan kalit bilan o'zi ulanishi (qayta juftlash faqat 401 da).
/// </summary>
public sealed class ReconnectTests : IAsyncLifetime
{
    private const string Lan = "http://192.168.1.19:5000";
    private const string Global = "https://oylik.example.uz";

    private readonly TempDb _db = new();
    private readonly TestClock _clock = new(At(2026, 11, 29, 8, 0));
    private readonly MemoryTokenStore _tokens = new();
    private FakeOylikApi _server = null!;
    private SyncEngine _sync = null!;
    private PairingService _pairing = null!;

    private LocalStore Store => _db.Store;

    public Task InitializeAsync()
    {
        _server = new FakeOylikApi(_clock).SeedDemo();
        Restart();
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    /// <summary>Ilova qayta ishga tushdi: yangi SyncEngine/PairingService — o'sha baza va SecureStorage (kalit).</summary>
    private void Restart()
    {
        _sync = new SyncEngine(Store, _server, _tokens, _clock) { LocalProbeTimeout = TimeSpan.FromMilliseconds(300) };
        _pairing = new PairingService(Store, _server, _tokens, _sync);
    }

    private static string Qr(string server, string? local) =>
        System.Text.Json.JsonSerializer.Serialize(new PairingQrPayload(server, FakeOylikApi.DemoInstallationId, "482913", local), Api.Json);

    private async Task PairByQrAsync(string server, string? local)
    {
        var p = PairingService.ParseQr(Qr(server, local))!;
        (await _pairing.PairAsync(p.Server, p.InstallationId, p.Code, "Qorovul-1", localServerInput: p.LocalServer)).Should().BeNull();
        _server.Log.Clear();
    }

    private IEnumerable<string> Calls(string prefix) => _server.Log.Where(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    // ---------- localhost filtri ----------

    [Theory]
    [InlineData("http://localhost:5000")]
    [InlineData("localhost:5000")]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("http://0.0.0.0:5000")]
    [InlineData("http://[::1]:5000")]
    public void Qr_with_loopback_local_server_is_ignored(string local)
    {
        var p = PairingService.ParseQr(Qr(Global, local));
        p.Should().NotBeNull();
        p!.LocalServer.Should().BeNull();
        p.Server.Should().Be(Global);
    }

    [Fact]
    public void Qr_with_lan_ip_is_kept()
    {
        PairingService.ParseQr(Qr(Global, Lan))!.LocalServer.Should().Be(Lan);
    }

    [Fact]
    public async Task Pairing_with_localhost_local_uses_only_global()
    {
        var p = PairingService.ParseQr(Qr(Global, "http://localhost:5000"))!;
        (await _pairing.PairAsync(p.Server, p.InstallationId, p.Code, "Qorovul-1", localServerInput: "http://localhost:5000")).Should().BeNull();
        var s = await Store.GetSettingsAsync();
        s.LocalServerUrl.Should().BeNull();
        s.HasLocalServer.Should().BeFalse();
        s.ActiveServerUrl.Should().Be(Global);

        _server.Log.Clear();
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok);
        Calls("http://localhost").Should().BeEmpty();
        Calls(Global).Should().NotBeEmpty();
        ServerRoutes.Describe(await Store.GetSettingsAsync()).Should().Be(Strings.ServerInternet);
    }

    [Fact]
    public async Task Manual_localhost_in_pair_form_is_ignored_not_an_error()
    {
        (await _pairing.PairAsync(Global, null, "482913", "Qorovul-1", localServerInput: "127.0.0.1:5000")).Should().BeNull();
        (await Store.GetSettingsAsync()).LocalServerUrl.Should().BeNull();
    }

    [Fact]
    public async Task Old_saved_localhost_local_is_skipped_by_sync()
    {
        await PairByQrAsync(Global, null);
        var s = await Store.GetSettingsAsync();
        s.LocalServerUrl = "http://localhost:5000"; // eski versiya saqlagan
        await Store.SaveSettingsAsync(s);
        s.HasLocalServer.Should().BeFalse();

        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok);
        Calls("http://localhost").Should().BeEmpty();
        (await Store.GetSettingsAsync()).ActiveServerUrl.Should().Be(Global);
    }

    [Fact]
    public async Task Settings_address_edit_drops_localhost()
    {
        await PairByQrAsync(Global, Lan);
        (await _pairing.UpdateAddressesAsync(Global, "localhost:5000")).Should().BeNull();
        (await Store.GetSettingsAsync()).LocalServerUrl.Should().BeNull();
    }

    // ---------- LAN → global ----------

    [Fact]
    public async Task Lan_first_then_global_fallback_and_label()
    {
        await PairByQrAsync(Global, Lan);
        var s = await Store.GetSettingsAsync();
        s.LocalServerUrl.Should().Be(Lan);
        s.ServerUrl.Should().Be(Global);
        ServerRoutes.Describe(s).Should().Be("LAN (192.168.1.19)");

        // LAN javob bermaydi (osilib qoladi) — qisqa timeout'dan keyin global.
        _server.Hanging.Add(Lan);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var r = await _sync.SyncAsync(force: true);
        r.Outcome.Should().Be(SyncOutcome.Ok);
        Calls(Lan).Should().NotBeEmpty("avval LAN sinaladi");
        s = await Store.GetSettingsAsync();
        s.ActiveServerUrl.Should().Be(Global);
        ServerRoutes.Describe(s).Should().Be(Strings.ServerInternet);

        // LAN qaytdi — 5 daqiqalik qayta tekshiruvda yana LAN.
        _server.Hanging.Remove(Lan);
        _clock.Advance(Api.LocalServerRecheckInterval);
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok);
        ServerRoutes.Describe(await Store.GetSettingsAsync()).Should().Be("LAN (192.168.1.19)");
    }

    // ---------- Qayta ishga tushganda avtomatik ulanish ----------

    [Fact]
    public async Task Restart_reconnects_with_saved_key_without_pairing()
    {
        await PairByQrAsync(Global, Lan);
        Restart();

        var s = await Store.GetSettingsAsync();
        s.IsPaired.Should().BeTrue("ilova asosiy ekrandan ochiladi, bog'lash so'ralmaydi");
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok); // ilova start: Start(kick) → force
        _server.Log.Should().NotContain(l => l.Contains("pair", StringComparison.OrdinalIgnoreCase), "kod qayta yuborilmaydi");
        ServerRoutes.Describe(await Store.GetSettingsAsync()).Should().Be("LAN (192.168.1.19)");
    }

    [Fact]
    public async Task Restart_with_server_down_shows_connecting_retries_with_backoff_and_recovers()
    {
        await PairByQrAsync(Global, Lan);
        _server.Unreachable.Add(Lan);
        _server.Unreachable.Add(Global);
        Restart();

        var r = await _sync.SyncAsync(force: true); // ilova start
        r.Outcome.Should().Be(SyncOutcome.Failed);
        var s = await Store.GetSettingsAsync();
        s.IsPaired.Should().BeTrue();
        s.Revoked.Should().BeFalse("server yo'qligi — qayta juftlash sababi emas");
        (await _tokens.GetAsync()).Should().NotBeNullOrEmpty();
        ServerRoutes.Describe(s).Should().Be(Strings.ServerConnecting);
        s.NextAttemptAt.Should().Be(_clock.GetUtcNow() + TimeSpan.FromMinutes(1));

        // Backoff ichida — urinmaydi; vaqti kelganda yana urinadi va oraliq o'sadi.
        (await _sync.SyncAsync(force: false)).Outcome.Should().Be(SyncOutcome.Skipped);
        _clock.Advance(TimeSpan.FromMinutes(1));
        (await _sync.SyncAsync(force: false)).Outcome.Should().Be(SyncOutcome.Failed);
        (await Store.GetSettingsAsync()).NextAttemptAt.Should().Be(_clock.GetUtcNow() + TimeSpan.FromMinutes(2));

        // Server qaytdi — o'zi ulanadi.
        _server.Unreachable.Clear();
        _clock.Advance(TimeSpan.FromMinutes(2));
        (await _sync.SyncAsync(force: false)).Outcome.Should().Be(SyncOutcome.Ok);
        s = await Store.GetSettingsAsync();
        s.ConsecutiveFailures.Should().Be(0);
        ServerRoutes.Describe(s).Should().Be("LAN (192.168.1.19)");
    }

    [Fact]
    public async Task Restart_with_revoked_key_401_asks_to_pair_again()
    {
        await PairByQrAsync(Global, Lan);
        _server.RevokeAll();
        Restart();

        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Revoked);
        var s = await Store.GetSettingsAsync();
        s.Revoked.Should().BeTrue();
        s.IsPaired.Should().BeFalse("faqat 401 da bog'lash ekrani");
        ServerRoutes.Describe(s).Should().Be(Strings.ServerNotConnected);
    }

    [Fact]
    public async Task Server_error_5xx_is_not_revoke()
    {
        await PairByQrAsync(Global, null);
        _server.HealthThrows = new ApiException(System.Net.HttpStatusCode.ServiceUnavailable, "503");
        Restart();
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Failed);
        var s = await Store.GetSettingsAsync();
        s.IsPaired.Should().BeTrue();
        ServerRoutes.Describe(s).Should().Be(Strings.ServerConnecting);
    }
}
