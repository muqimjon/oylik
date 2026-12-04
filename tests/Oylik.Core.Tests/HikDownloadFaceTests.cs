using System.Net;
using System.Text;
using System.Text.Json;
using Oylik.Data.Terminal;

namespace Oylik.Core.Tests;

/// <summary>
/// <see cref="HikTerminalClient.DownloadFaceAsync"/>: FDSearch (FPID = tabel) → faceURL → GET → JPEG; yuz yo'q → null;
/// tarmoq xatosi → <see cref="TerminalException"/>. Terminal — soxta HTTP handler (manzil — hujjatlar diapazoni 192.0.2.x).
/// </summary>
public sealed class HikDownloadFaceTests
{
    private const string Base = "http://192.0.2.10";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];

    private sealed class FakeTerminal(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri!.ToString(), body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static HikTerminalClient Client(FakeTerminal handler) => new(Base, "admin", "x", new HttpClient(handler));

    [Theory]
    [InlineData("http://192.0.2.10/LOCALS/pic/enrlFace/0/0000000007.jpg@WEB000000000020")]
    [InlineData("/LOCALS/pic/enrlFace/0/0000000007.jpg")]
    public async Task Downloads_the_face_jpeg_for_the_employee_number(string faceUrl)
    {
        var handler = new FakeTerminal((req, _) => req.Method == HttpMethod.Post
            ? Json(new { responseStatusStrg = "OK", numOfMatches = 1, MatchList = new[] { new { FPID = "7", faceURL = faceUrl } } })
            : Bytes(Jpeg));
        using var client = Client(handler);

        var bytes = await client.DownloadFaceAsync("7");

        bytes.Should().Equal(Jpeg);
        var search = handler.Requests[0];
        search.Method.Should().Be(HttpMethod.Post);
        search.Url.Should().Be($"{Base}/ISAPI/Intelligent/FDLib/FDSearch?format=json");
        using var body = JsonDocument.Parse(search.Body!);
        body.RootElement.GetProperty("FPID").GetString().Should().Be("7");
        body.RootElement.GetProperty("FDID").GetString().Should().Be("1");
        body.RootElement.GetProperty("faceLibType").GetString().Should().Be("blackFD");
        body.RootElement.GetProperty("maxResults").GetInt32().Should().Be(1);
        handler.Requests[1].Method.Should().Be(HttpMethod.Get);
        handler.Requests[1].Url.Should().StartWith($"{Base}/LOCALS/pic/enrlFace/0/0000000007.jpg");
    }

    [Fact]
    public async Task No_face_returns_null()
    {
        using var empty = Client(new FakeTerminal((_, _) => Json(new { responseStatusStrg = "NO MATCH", numOfMatches = 0, MatchList = Array.Empty<object>() })));
        (await empty.DownloadFaceAsync("7")).Should().BeNull();

        using var missingList = Client(new FakeTerminal((_, _) => Json(new { responseStatusStrg = "NO MATCH", numOfMatches = 0 })));
        (await missingList.DownloadFaceAsync("7")).Should().BeNull();

        using var notFound = Client(new FakeTerminal((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound)));
        (await notFound.DownloadFaceAsync("7")).Should().BeNull();

        using var otherPerson = Client(new FakeTerminal((_, _) =>
            Json(new { MatchList = new[] { new { FPID = "8", faceURL = "/LOCALS/pic/8.jpg" } } })));
        (await otherPerson.DownloadFaceAsync("7")).Should().BeNull("boshqa xodimning yuzi qaytarilmaydi");
    }

    [Fact]
    public async Task Network_and_terminal_errors_become_terminal_exceptions()
    {
        using var offline = Client(new FakeTerminal((_, _) => throw new HttpRequestException("ulanish rad etildi")));
        (await offline.Invoking(c => c.DownloadFaceAsync("7")).Should().ThrowAsync<TerminalException>())
            .Which.Message.Should().Contain("ulanib bo'lmadi");

        using var wrongPassword = Client(new FakeTerminal((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        (await wrongPassword.Invoking(c => c.DownloadFaceAsync("7")).Should().ThrowAsync<TerminalException>())
            .Which.Status.Should().Be(HttpStatusCode.Unauthorized);

        using var imageFails = Client(new FakeTerminal((req, _) => req.Method == HttpMethod.Post
            ? Json(new { MatchList = new[] { new { FPID = "7", faceURL = "/LOCALS/pic/7.jpg" } } })
            : throw new HttpRequestException("uzildi")));
        await imageFails.Invoking(c => c.DownloadFaceAsync("7")).Should().ThrowAsync<TerminalException>();
    }
}
