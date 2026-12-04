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
        // Soxta taymerli soat — real vaqt yo'q: kutish faqat Advance() bilan o'tadi
        var clock = new TimerClock(new DateTimeOffset(2026, 10, 13, 9, 0, 0, TimeSpan.Zero));
        var pacer = new SyncPacer(clock);
        pacer.Synced(Settings(), RealtimeState.Connected); // 5 daqiqa keyin
        var start = clock.GetUtcNow();
        var wait = pacer.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        await clock.TimerDueAt(start + TimeSpan.FromSeconds(30)); // max (30 s) bilan kutmoqda
        wait.IsCompleted.Should().BeFalse();

        pacer.Nudge();
        await clock.TimerDueAt(start + SyncPacer.NudgeDebounce); // turtki uyg'otdi — endi debounce (1 s) gacha
        wait.IsCompleted.Should().BeFalse("debounce o'tmagan");

        clock.Advance(SyncPacer.NudgeDebounce);
        await wait.WaitAsync(TimeSpan.FromSeconds(30));
        pacer.IsDue.Should().BeTrue();
    }

    /// <summary>Taymerli soxta soat: <see cref="Advance"/> muddati kelgan taymerlarni chaqiradi; <see cref="TimerDueAt"/> — aniq signal.</summary>
    private sealed class TimerClock(DateTimeOffset now) : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = now;
        private TaskCompletionSource _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() { lock (_lock) return _now; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            TaskCompletionSource created;
            var timer = new Timer(this, callback, state);
            lock (_lock)
            {
                timer.Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : _now + dueTime;
                _timers.Add(timer);
                created = _created;
                _created = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            created.TrySetResult();
            return timer;
        }

        /// <summary>Shu vaqtga mo'ljallangan faol taymer paydo bo'lguncha kutadi (30 s — faqat xato holatida).</summary>
        public async Task TimerDueAt(DateTimeOffset due)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                Task next;
                lock (_lock)
                {
                    if (_timers.Any(t => !t.Disposed && t.Due == due))
                        return;
                    next = _created.Task;
                }
                var remaining = deadline - DateTime.UtcNow;
                remaining.Should().BePositive($"{due:HH:mm:ss} ga taymer kutilgan edi");
                await Task.WhenAny(next, Task.Delay(remaining));
            }
        }

        public void Advance(TimeSpan by)
        {
            List<Timer> due;
            lock (_lock)
            {
                _now += by;
                due = _timers.Where(t => !t.Disposed && t.Due <= _now).ToList();
                foreach (var t in due)
                    t.Due = DateTimeOffset.MaxValue; // bir martalik (Task.Delay)
            }
            foreach (var t in due)
                t.Fire();
        }

        private sealed class Timer(TimerClock owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; set; }
            public bool Disposed { get; private set; }

            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._lock)
                    Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._now + dueTime;
                return true;
            }

            public void Dispose()
            {
                lock (owner._lock)
                    Disposed = true;
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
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
