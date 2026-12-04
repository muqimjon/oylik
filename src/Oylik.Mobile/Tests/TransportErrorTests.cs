using System.Net;
using Oylik.Contracts;
using Oylik.Mobile.Logic;
using Oylik.Mobile.Logic.Data;
using Oylik.Mobile.Logic.Sync;
using static Oylik.Mobile.Tests.TestClock;

namespace Java.IO
{
    /// <summary>Android'dagi Java.IO.IOException o'rnini bosuvchi (Logic tur nomi bo'yicha taniydi).</summary>
    public class IOException(string message) : Exception(message);
}

namespace Oylik.Mobile.Tests
{
    /// <summary>
    /// v10 smoke (2026-12-04): tarmoq qayta ulanayotganda Android <see cref="WebException"/> ("Canceled") tashladi —
    /// tarmoq xatosi sifatida tanilishi kerak: backoff, «ulanmoqda…», Attempts++; kutilmagan xato bo'lib chiqmasin.
    /// </summary>
    public sealed class TransportErrorTests : IAsyncLifetime
    {
        private const string Global = "https://oylik.example.uz";

        private readonly TempDb _db = new();
        private readonly TestClock _clock = new(At(2026, 12, 4, 9, 0));
        private readonly MemoryTokenStore _tokens = new();
        private LocalStore Store => _db.Store;

        public async Task InitializeAsync()
        {
            var fake = new FakeOylikApi(_clock).SeedDemo();
            var sync = new SyncEngine(Store, fake, _tokens, _clock);
            (await new PairingService(Store, fake, _tokens, sync).PairAsync(Global, FakeOylikApi.DemoInstallationId, "482913", "Qorovul-1"))
                .Should().BeNull();
        }

        public Task DisposeAsync() => _db.DisposeAsync().AsTask();

        private sealed class ThrowingHandler(Func<Exception> make) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromException<HttpResponseMessage>(make());
        }

        private static HttpOylikApi Api(Func<Exception> make) => new(new HttpClient(new ThrowingHandler(make)));

        public static TheoryData<string> Errors => ["web", "web-java", "io", "java-io", "http"];

        private static Exception Make(string kind) => kind switch
        {
            "web" => new WebException("Canceled"),
            "web-java" => new WebException("Canceled", new Java.IO.IOException("Canceled")),
            "io" => new IOException("Connection reset"),
            "java-io" => new Java.IO.IOException("Canceled"),
            _ => new HttpRequestException("No route to host"),
        };

        [Theory]
        [MemberData(nameof(Errors))]
        public async Task Transport_errors_become_network_ApiException(string kind)
        {
            var act = () => Api(() => Make(kind)).HealthAsync(Global);
            (await act.Should().ThrowAsync<ApiException>()).Which.IsNetwork.Should().BeTrue();
        }

        [Fact]
        public async Task Unrelated_exception_is_not_swallowed()
        {
            var act = () => Api(() => new InvalidOperationException("bug")).HealthAsync(Global);
            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        [Fact]
        public async Task Caller_cancellation_is_not_turned_into_network_error()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var act = () => Api(() => new WebException("Canceled")).HealthAsync(Global, cts.Token);
            await act.Should().ThrowAsync<WebException>();
        }

        [Theory]
        [MemberData(nameof(Errors))]
        public async Task Sync_on_webexception_backs_off_shows_connecting_and_counts_attempts(string kind)
        {
            var att = new AttendanceService(Store, _clock);
            var emp = (await Store.GetEmployeesAsync()).First().Id;
            var id = (await att.RecordAsync(emp, AttendanceType.In)).Recorded!.Id;

            var sync = new SyncEngine(Store, Api(() => Make(kind)), _tokens, _clock);
            var r = await sync.SyncAsync(force: true);

            r.Outcome.Should().Be(SyncOutcome.Failed);
            r.Error.Should().Be(Strings.ErrNoNetwork);
            var s = await Store.GetSettingsAsync();
            s.IsPaired.Should().BeTrue();
            s.Revoked.Should().BeFalse();
            s.ConsecutiveFailures.Should().Be(1);
            s.NextAttemptAt.Should().Be(_clock.GetUtcNow() + TimeSpan.FromMinutes(1));
            ServerRoutes.Describe(s).Should().Be(Strings.ServerConnecting);
            var e = (await Store.FindEventAsync(id))!;
            e.SyncState.Should().Be(SyncState.Pending);
            e.Attempts.Should().Be(1);

            // Backoff: oraliq ichida urinmaydi, keyin yana urinadi va oraliq o'sadi.
            (await sync.SyncAsync(force: false)).Outcome.Should().Be(SyncOutcome.Skipped);
            _clock.Advance(TimeSpan.FromMinutes(1));
            (await sync.SyncAsync(force: false)).Outcome.Should().Be(SyncOutcome.Failed);
            (await Store.GetSettingsAsync()).NextAttemptAt.Should().Be(_clock.GetUtcNow() + TimeSpan.FromMinutes(2));
            (await Store.FindEventAsync(id))!.Attempts.Should().Be(2);
        }
    }
}
