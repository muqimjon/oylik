using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Oylik.Contracts;

namespace Oylik.Server.Tests;

/// <summary>6.1: server kimligi — bazada saqlanadi (seed'siz), health javobida serverId va lanPort.</summary>
public sealed class ServerIdentityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oylik-server-identity-" + Guid.NewGuid().ToString("N"));

    public ServerIdentityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>Bir xil SQLite fayli bilan server (qayta ishga tushirishni taqlid qiladi).</summary>
    private sealed class Host(string database, int? lanPort) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Oylik:Database", "sqlite");
            builder.UseSetting("ConnectionStrings:Oylik", $"Data Source={database};Pooling=False");
            builder.UseSetting("Oylik:RegistrationKey", TestServer.RegistrationKey);
            if (lanPort is { } port)
                builder.UseSetting("Server:LanPort", port.ToString());
        }
    }

    private static async Task<HealthResponse> HealthAsync(WebApplicationFactory<Program> host) =>
        (await host.CreateClient().GetFromJsonAsync<HealthResponse>(Api.Routes.Health, Api.Json))!;

    [Fact]
    public async Task Server_id_is_created_once_and_survives_a_restart_on_the_same_database()
    {
        var database = Path.Combine(_dir, "server.db");
        Guid first;
        using (var host = new Host(database, 5123))
        {
            var health = await HealthAsync(host);
            health.Status.Should().Be("ok");
            health.ServerId.Should().NotBeNull().And.NotBe(Guid.Empty);
            health.LanPort.Should().Be(5123);
            first = health.ServerId!.Value;
            (await HealthAsync(host)).ServerId.Should().Be(first);
        }

        using (var restarted = new Host(database, null))
        {
            var health = await HealthAsync(restarted);
            health.ServerId.Should().Be(first, "o'sha baza — o'sha server");
            health.LanPort.Should().BeNull("Server:LanPort berilmagan");
            using var scope = restarted.Services.CreateScope();
            (await scope.ServiceProvider.GetRequiredService<ServerDb>().ServerIdentities.CountAsync()).Should().Be(1);
        }

        using var other = new Host(Path.Combine(_dir, "other.db"), null);
        (await HealthAsync(other)).ServerId.Should().NotBe(first, "yangi baza — yangi server (kalitdan hosil qilinmaydi)");
    }

    [Fact]
    public void Server_identity_is_not_seeded_in_the_model()
    {
        using var host = new TestServer();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ServerDb>();
        db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model.FindEntityType(typeof(ServerIdentity))!.GetSeedData().Should().BeEmpty("seed'ga yozilmaydi");
    }
}
