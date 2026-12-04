using Oylik.Contracts;
using Oylik.Mobile.Logic;
using Oylik.Mobile.Logic.Data;
using Oylik.Mobile.Logic.Rules;
using Oylik.Mobile.Logic.Sync;
using static Oylik.Mobile.Tests.TestClock;

namespace Oylik.Mobile.Tests;

/// <summary>
/// v11 smoke (2026-12-04): [Uzish] paytida fon sinxroni Uzishdan oldin o'qigan sozlamalarni ustidan saqladi —
/// kursor (LastSeq), eski DeviceId va «uzilgan» qaytdi, Sent voqealar esa o'chirilgan edi; qayta juftlashdan keyin
/// boshqa qurilma voqealari kelmadi va «Ichkarida» xodim «—» ko'rindi.
/// </summary>
public sealed class UnpairRaceTests : IAsyncLifetime
{
    private const string Global = "https://oylik.example.uz";

    private readonly TempDb _db = new();
    private readonly TestClock _clock = new(At(2026, 12, 4, 9, 0));
    private readonly MemoryTokenStore _tokens = new();
    private FakeOylikApi _server = null!;
    private SyncEngine _sync = null!;
    private PairingService _pairing = null!;
    private AttendanceService _att = null!;

    private LocalStore Store => _db.Store;

    public async Task InitializeAsync()
    {
        _server = new FakeOylikApi(_clock).SeedDemo();
        _sync = new SyncEngine(Store, _server, _tokens, _clock);
        _pairing = new PairingService(Store, _server, _tokens, _sync);
        _att = new AttendanceService(Store, _clock);
        (await PairAsync()).Should().BeNull();
    }

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private Task<string?> PairAsync() =>
        _pairing.PairAsync(Global, FakeOylikApi.DemoInstallationId, "482913", "Qorovul-1");

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("shart bajarilmadi");
            await Task.Delay(5);
        }
    }

    /// <summary>Boshqa qurilma (qorovul-2 / desktop) yozgan voqea — "Ichkarida".</summary>
    private async Task<Guid> OtherDeviceInsideAsync()
    {
        var emp = (await Store.GetEmployeesAsync()).OrderBy(e => e.FullName).First().Id;
        _server.AddServerEvent(emp, AttendanceType.In, _clock.GetUtcNow().AddHours(-1), Guid.NewGuid());
        return emp;
    }

    [Fact]
    public async Task Unpair_waits_for_running_sync_and_is_not_overwritten()
    {
        await OtherDeviceInsideAsync();
        _clock.Advance(TimeSpan.FromMinutes(2));

        var (arrived, release) = _server.Hold(Global);
        var syncTask = _sync.SyncAsync(force: true);
        await arrived.WaitAsync(TimeSpan.FromSeconds(10));           // sinxron sozlamalarni o'qigan va serverda kutmoqda

        var unpair = _pairing.UnpairAsync();
        await WaitUntil(() => _sync.ExclusiveWaiters == 1 || unpair.IsCompleted);
        unpair.IsCompleted.Should().BeFalse("Uzish ishlab turgan sinxron tugashini kutadi");

        release();
        await syncTask;
        await unpair;

        var s = await Store.GetSettingsAsync();
        s.DeviceId.Should().Be(Guid.Empty);
        s.Revoked.Should().BeFalse("foydalanuvchi o'zi uzdi — «Qurilma uzilgan» emas");
        s.LastSeq.Should().Be(0);
        s.IsPaired.Should().BeFalse();
        (await _tokens.GetAsync()).Should().BeNullOrEmpty();

        // Keyingi sinxron — bog'lanmagan (401/Revoked emas → bog'lash ekranida «uzilgan» yozuvi chiqmaydi).
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.NotPaired);
        (await Store.GetSettingsAsync()).Revoked.Should().BeFalse();
    }

    [Fact]
    public async Task Repair_to_same_installation_pulls_other_device_events_again()
    {
        var emp = await OtherDeviceInsideAsync();
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok);
        (await _att.GetPresenceAsync([emp]))[emp].Kind.Should().Be(PresenceKind.Inside);
        (await Store.GetSettingsAsync()).LastSeq.Should().BeGreaterThan(0);

        await _pairing.UnpairAsync();
        (await _att.GetPresenceAsync([emp]))[emp].Kind.Should().NotBe(PresenceKind.Inside, "Uzish yuborilgan voqealarni tozalaydi");

        // Qayta juftlash (yangi kod) — kursor 0, tarix qayta tortiladi.
        _clock.Advance(TimeSpan.FromMinutes(1));
        (await PairAsync()).Should().BeNull();
        (await _att.GetPresenceAsync([emp]))[emp].Kind.Should().Be(PresenceKind.Inside);
    }

    [Fact]
    public async Task Repair_resets_cursor_even_if_stale_cursor_survived()
    {
        var emp = await OtherDeviceInsideAsync();
        (await _sync.SyncAsync(force: true)).Outcome.Should().Be(SyncOutcome.Ok);
        var seq = (await Store.GetSettingsAsync()).LastSeq;

        // Eski versiyadagi race natijasi: voqealar o'chirilgan, kursor esa eski qiymatda, «uzilgan».
        await Store.ClearForUnpairAsync();
        var s = await Store.GetSettingsAsync();
        s.Revoked = true;
        s.LastSeq = seq;
        await Store.SaveSettingsAsync(s);

        (await PairAsync()).Should().BeNull();
        (await _att.GetPresenceAsync([emp]))[emp].Kind.Should().Be(PresenceKind.Inside);
    }
}
