using Oylik.Contracts;
using Oylik.Core.Domain;
using Oylik.Data.Sync;

namespace Oylik.Core.Tests;

/// <summary>Bosqich 4: sinxron ritmi — adaptiv polling, turtki debounce, Seq bo'yicha ortiqcha turtkini o'tkazib yuborish.</summary>
public sealed class SyncPacerTests
{
    private readonly TestClock _clock = TestClock.Default();

    private static AppSettings Settings(bool polling = true, int seconds = 30, bool onlyWhenDisconnected = true) =>
        new() { PollingEnabled = polling, PollingIntervalSeconds = seconds, PollingOnlyWhenDisconnected = onlyWhenDisconnected };

    [Theory]
    [InlineData(RealtimeState.Connected, true, true, 300)]   // ulangan — faqat xavfsizlik ritmi
    [InlineData(RealtimeState.Connected, true, false, 30)]   // «faqat uzilganda» o'chiq — interval ham ishlaydi
    [InlineData(RealtimeState.Connected, false, false, 300)] // polling o'chiq — xavfsizlik ritmi
    [InlineData(RealtimeState.Disconnected, true, true, 30)]
    [InlineData(RealtimeState.Off, true, true, 30)]
    [InlineData(RealtimeState.Disconnected, false, true, 300)] // polling o'chiq ham — hech qachon "hech qachon" emas
    [InlineData(RealtimeState.Off, false, true, 300)]
    public void Next_delay_depends_on_hub_state_and_settings(RealtimeState state, bool polling, bool onlyWhenDisconnected, int expectedSeconds) =>
        SyncPacer.NextDelay(Settings(polling, 30, onlyWhenDisconnected), state).Should().Be(TimeSpan.FromSeconds(expectedSeconds));

    [Theory]
    [InlineData(1, 5)]
    [InlineData(99_999, 3600)]
    [InlineData(10, 10)]
    public void Polling_interval_is_clamped(int seconds, int expected) =>
        SyncPacer.PollingInterval(Settings(seconds: seconds)).Should().Be(TimeSpan.FromSeconds(expected));

    [Fact]
    public void Events_nudge_already_covered_by_the_cursor_is_skipped()
    {
        SyncPacer.Wants(new SyncNudge(SyncTopic.Events, 10), lastEventSeq: 10).Should().BeFalse("o'zimiz allaqachon tortganmiz");
        SyncPacer.Wants(new SyncNudge(SyncTopic.Events, 11), lastEventSeq: 10).Should().BeTrue();
        SyncPacer.Wants(new SyncNudge(SyncTopic.Events), lastEventSeq: 10).Should().BeTrue("Seq'siz — har ehtimolga");
        SyncPacer.Wants(new SyncNudge(SyncTopic.Employees), lastEventSeq: 10).Should().BeTrue();
    }

    [Fact]
    public void Nudge_only_brings_the_next_sync_closer()
    {
        var pacer = new SyncPacer(_clock);
        pacer.IsDue.Should().BeTrue("hali sinxron bo'lmagan");
        pacer.Synced(Settings(), RealtimeState.Connected);
        pacer.NextSyncAt.Should().Be(_clock.GetUtcNow() + SyncPacer.SafetyInterval);

        pacer.Nudge();
        pacer.NextSyncAt.Should().Be(_clock.GetUtcNow() + SyncPacer.NudgeDebounce);
        _clock.Now += TimeSpan.FromMilliseconds(500);
        pacer.Nudge();
        pacer.NextSyncAt.Should().Be(_clock.GetUtcNow() - TimeSpan.FromMilliseconds(500) + SyncPacer.NudgeDebounce, "debounce uzaymaydi");
        pacer.IsDue.Should().BeFalse();
        _clock.Now += TimeSpan.FromMilliseconds(500);
        pacer.IsDue.Should().BeTrue();
    }

    [Fact]
    public void Reconnect_syncs_now_first_connect_and_disconnect_do_not()
    {
        var s = Settings();
        var pacer = new SyncPacer(_clock);
        pacer.Synced(s, RealtimeState.Connected);

        pacer.StateChanged(s, RealtimeState.Connecting, RealtimeState.Connected);
        pacer.IsDue.Should().BeFalse("birinchi ulanish sinxrondan keyin — qayta sinxron shart emas");

        pacer.StateChanged(s, RealtimeState.Connected, RealtimeState.Disconnected);
        pacer.NextSyncAt.Should().Be(_clock.GetUtcNow() + TimeSpan.FromSeconds(30), "uzildi — polling intervaliga tushadi");

        pacer.StateChanged(s, RealtimeState.Disconnected, RealtimeState.Connected);
        pacer.IsDue.Should().BeTrue("qayta ulandi — uzilish paytidagi turtkilar yo'qolgan, catch-up");
    }

    [Fact]
    public async Task Wait_wakes_up_early_on_nudge()
    {
        var pacer = new SyncPacer(); // haqiqiy soat — kutish haqiqiy
        pacer.Synced(Settings(), RealtimeState.Connected); // 5 daqiqa keyin
        var started = DateTime.UtcNow;
        var wait = pacer.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        await Task.Delay(50);
        wait.IsCompleted.Should().BeFalse();
        pacer.Nudge();
        await wait.WaitAsync(TimeSpan.FromSeconds(10));
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(5), "turtki — debounce (1 s) dan keyin uyg'onadi");
        pacer.IsDue.Should().BeTrue();
    }

    [Fact]
    public async Task Wait_returns_after_max_when_nothing_happens()
    {
        var pacer = new SyncPacer();
        pacer.Synced(Settings(), RealtimeState.Connected);
        await pacer.WaitAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        pacer.IsDue.Should().BeFalse();
    }
}
