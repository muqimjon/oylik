using System.Net;
using System.Net.Http.Json;
using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Oylik.Contracts;
using Oylik.Data;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Tests;

/// <summary>Bosqich 3: Sozlamalar → Server — ko'p-zavod ulanish formasi (tekshiruvlar; to'liq oqim Server.Tests'da).</summary>
public sealed class JoinSettingsTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-join-tests-" + Guid.NewGuid().ToString("N"));
    private PayrollService _service = null!;
    private MainWindowViewModel _main = null!;

    public async Task InitializeAsync()
    {
        var paths = new AppPaths(_home);
        paths.EnsureCreated();
        _service = new PayrollService(paths, TimeProvider.System);
        _main = new MainWindowViewModel(_service, paths) { NoSync = true };
        await _main.InitializeAsync();
        _main.Settings.Load();
    }

    public Task DisposeAsync()
    {
        _main.Dispose();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Join_form_validates_before_contacting_the_server()
    {
        var s = _main.Settings;
        s.IsServerConfigured.Should().BeFalse("ulanmagan — «mavjud o'rnatmaga ulanish» formasi ko'rinadi");

        await s.JoinInstallationCommand.ExecuteAsync(null);
        s.ServerMessage.Should().Be(Strings.ServerUrlRequired);

        s.GlobalServerUrl = "http://127.0.0.1:9";
        s.JoinInstallationId = "bu-id-emas";
        await s.JoinInstallationCommand.ExecuteAsync(null);
        s.ServerMessage.Should().Be(Strings.JoinInstallationIdInvalid);

        s.JoinInstallationId = Guid.NewGuid().ToString();
        await s.JoinInstallationCommand.ExecuteAsync(null);
        s.ServerMessage.Should().Be(Strings.JoinCodeRequired);
        _service.Settings.TabelBase.Should().Be(0, "hech narsa saqlanmadi");
    }

    /// <summary>
    /// Soxta server: ro'yxatdan o'tish so'rovini yozib oladi; boshqa yo'llar — 503 (sinxron xato, test uchun ahamiyatsiz).
    /// 6.1: health — manzil (host:port) bo'yicha server ID (<see cref="Ids"/>, standart <see cref="ServerId"/>); <see cref="Dead"/> — ulanib bo'lmaydi.
    /// </summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public RegisterInstallationRequest? Registered { get; private set; }
        public Guid ServerId { get; set; } = new("11111111-2222-3333-4444-555555555555");
        public Dictionary<string, Guid?> Ids { get; } = [];
        public HashSet<string> Dead { get; } = [];
        public List<string> Keyed { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Authority;
            if (Dead.Contains(host))
                throw new HttpRequestException(HttpRequestError.ConnectionError, "ulanish rad etildi");
            if (request.Headers.Contains(Api.ApiKeyHeader))
                Keyed.Add(host);
            if (request.RequestUri.AbsolutePath == Api.Routes.Health)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new HealthResponse("ok", DateTimeOffset.UtcNow, "test",
                        Ids.TryGetValue(host, out var id) ? id : ServerId, 5000), options: Api.Json),
                };
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.TrimEnd('/') == Api.Routes.Installations)
            {
                Registered = await request.Content!.ReadFromJsonAsync<RegisterInstallationRequest>(Api.Json, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new RegisterInstallationResponse(Registered!.InstallationId!.Value, "yangi-desktop-kaliti"), options: Api.Json),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
    }

    private sealed class ConfirmDialogs : IDialogs
    {
        public List<string> Asked { get; } = [];
        public bool Answer { get; set; } = true;
        public List<bool> DefaultNo { get; } = [];
        public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false)
        {
            Asked.Add(message);
            DefaultNo.Add(defaultNo);
            return Task.FromResult(Answer);
        }
        public Task MessageAsync(string title, string message) => Task.CompletedTask;
        public Task<int> ChooseAsync(string title, string message, params string[] options) => Task.FromResult(-1);
        public Task<string?> PickOpenExcelAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveExcelAsync(string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task ShowDialogAsync(Avalonia.Controls.Window dialog) => Task.CompletedTask;
        public Task<string[]?> PromptFieldsAsync(string title, string message, params (string Label, string Value, string? Watermark)[] fields) =>
            Task.FromResult<string[]?>(null);
        public Task<string?> PromptAsync(string title, string message, string? watermark = null) => Task.FromResult<string?>(null);
    }

    private async Task<(MainWindowViewModel Main, PayrollService Service, FakeServer Server, ConfirmDialogs Dialogs)> RestoreSetupAsync()
    {
        var home = Path.Combine(_home, "restore");
        var paths = new AppPaths(home);
        paths.EnsureCreated();
        var service = new PayrollService(paths, TimeProvider.System);
        var dialogs = new ConfirmDialogs();
        var main = new MainWindowViewModel(service, paths, dialogs) { NoSync = true };
        await main.InitializeAsync();
        var server = new FakeServer();
        main.Sync.Http = new HttpClient(server);
        main.Settings.Load();
        main.Settings.GlobalServerUrl = "http://192.0.2.20:5000";
        main.Settings.RegistrationKey = "kalit";
        return (main, service, server, dialogs);
    }

    [AvaloniaFact]
    public async Task Restore_id_is_sent_and_on_success_settings_switch_to_that_installation_with_full_pull()
    {
        var (main, service, server, dialogs) = await RestoreSetupAsync();
        try
        {
            var own = service.Settings.InstallationId;
            var restore = Guid.NewGuid();
            await service.CreateEmployeeAsync("Нодир", 5_000_000, null, null); // lokal xodim — tasdiq so'raladi

            main.Settings.RestoreInstallationId = "bu-id-emas";
            await main.Settings.ConnectCommand.ExecuteAsync(null);
            main.Settings.ServerMessage.Should().Be(Strings.RestoreInstallationIdInvalid);
            server.Registered.Should().BeNull();

            dialogs.Answer = false;
            main.Settings.RestoreInstallationId = restore.ToString();
            await main.Settings.ConnectCommand.ExecuteAsync(null);
            dialogs.Asked.Should().ContainSingle().Which.Should().Be(Strings.ConfirmRestoreInstallation(restore));
            server.Registered.Should().BeNull("tasdiqlanmadi");

            dialogs.Answer = true;
            await main.Settings.ConnectCommand.ExecuteAsync(null);

            server.Registered!.InstallationId.Should().Be(restore, "so'rovda tiklanadigan o'rnatma ID ketadi");
            server.Registered.RegistrationKey.Should().Be("kalit");
            var s = service.Settings;
            s.InstallationId.Should().Be(restore).And.NotBe(own);
            SecretProtector.Unprotect(s.ApiKey!).Should().Be("yangi-desktop-kaliti");
            s.EmployeesSyncedAt.Should().BeNull("to'liq pull");
            s.LastEventSeq.Should().Be(0);
            s.TabelBase.Should().Be(0, "asosiy mashina");
            main.Settings.RestoreInstallationId.Should().BeEmpty();
            main.Settings.InstallationId.Should().Be(restore.ToString());
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Without_restore_id_registration_uses_own_installation_id()
    {
        var (main, service, server, dialogs) = await RestoreSetupAsync();
        try
        {
            var own = service.Settings.InstallationId;
            await main.Settings.ConnectCommand.ExecuteAsync(null);
            server.Registered!.InstallationId.Should().Be(own);
            service.Settings.InstallationId.Should().Be(own);
            dialogs.Asked.Should().BeEmpty();
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Join_code_needs_a_configured_server()
    {
        await _main.Settings.CreateJoinCodeCommand.ExecuteAsync(null);
        _main.Settings.ServerMessage.Should().Be(Strings.ServerNotConfigured);
        _main.Settings.JoinCodeText.Should().BeNull();
    }

    // ---------- 6.1: server kimligi va manzilni o'zi topish ----------

    private static readonly Guid OldServer = new("99999999-8888-7777-6666-555555555555");

    [AvaloniaFact]
    public async Task Local_and_global_of_different_servers_are_not_saved()
    {
        var (main, service, server, _) = await RestoreSetupAsync();
        try
        {
            main.Settings.LocalServerUrl = "http://192.0.2.21:5000";
            server.Ids["192.0.2.21:5000"] = OldServer;
            await main.Settings.ConnectCommand.ExecuteAsync(null);

            main.Settings.ServerMessage.Should().Be(Strings.ServerAddressesDiffer);
            server.Registered.Should().BeNull("hech narsa yuborilmadi");
            service.Settings.ServerUrl.Should().BeNull();
            service.Settings.LocalServerUrl.Should().BeNull();
            service.Settings.ServerId.Should().BeNull();
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task First_successful_registration_remembers_the_server_id()
    {
        var (main, service, server, _) = await RestoreSetupAsync();
        try
        {
            await main.Settings.ConnectCommand.ExecuteAsync(null);
            service.Settings.ServerId.Should().Be(server.ServerId);
            service.Settings.ApiKey.Should().NotBeNull();
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    /// <summary>Ulangan (eski server ID eslab qolingan) holatda boshqa serverning manzili kiritildi: tasdiq, standart «Yo'q».</summary>
    private static async Task ConnectedToOldServerAsync(MainWindowViewModel main, PayrollService service)
    {
        await service.SaveServerConnectionAsync(null, "http://192.0.2.30:5000", SecretProtector.Protect("eski-kalit"), OldServer);
        main.Settings.Load();
        main.Settings.RegistrationKey = "";
        main.Settings.GlobalServerUrl = "http://192.0.2.20:5000"; // FakeServer — boshqa ID
    }

    [AvaloniaFact]
    public async Task Another_server_needs_confirmation_and_no_keeps_everything()
    {
        var (main, service, server, dialogs) = await RestoreSetupAsync();
        try
        {
            await ConnectedToOldServerAsync(main, service);
            var installation = service.Settings.InstallationId;
            dialogs.Answer = false;

            await main.Settings.ConnectCommand.ExecuteAsync(null);

            dialogs.Asked.Should().Equal(Strings.ConfirmSwitchServer);
            dialogs.DefaultNo.Should().Equal([true], "standart tugma «Yo'q» — Enter rad etadi");
            main.Settings.ServerMessage.Should().Be(Strings.ServerSwitchCancelled);
            service.Settings.ServerId.Should().Be(OldServer);
            service.Settings.ServerUrl.Should().Be("http://192.0.2.30:5000");
            SecretProtector.Unprotect(service.Settings.ApiKey!).Should().Be("eski-kalit");
            service.Settings.InstallationId.Should().Be(installation);
            server.Keyed.Should().BeEmpty("boshqa serverga kalit yuborilmaydi");
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Yes_switches_to_the_new_server_clears_the_key_and_keeps_the_installation()
    {
        var (main, service, server, dialogs) = await RestoreSetupAsync();
        try
        {
            await ConnectedToOldServerAsync(main, service);
            var installation = service.Settings.InstallationId;
            dialogs.Answer = true;

            await main.Settings.ConnectCommand.ExecuteAsync(null);

            main.Settings.ServerMessage.Should().Be(Strings.ServerSwitched);
            service.Settings.ServerId.Should().Be(server.ServerId);
            service.Settings.ApiKey.Should().BeNull("ulanish kaliti bekor");
            service.Settings.ServerUrl.Should().Be("http://192.0.2.20:5000");
            service.Settings.InstallationId.Should().Be(installation);
            main.Settings.IsServerConfigured.Should().BeFalse("«Ulanmagan» — ro'yxatdan o'tish formasi");
            main.Sync.StatusText.Should().Be(Strings.ServerNotConfigured);
            server.Keyed.Should().BeEmpty();
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Only_global_address_finds_the_local_server_on_the_lan_and_saves_it()
    {
        var (main, service, server, _) = await RestoreSetupAsync();
        try
        {
            const string found = "http://192.168.7.23:5000";
            var probed = 0;
            main.Sync.Discovery = new Oylik.Data.Sync.ServerDiscovery(TimeProvider.System,
                () => [new("Ethernet", "Ethernet", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true,
                    [IPAddress.Parse("192.168.7.10")], true)],
                (url, _) =>
                {
                    Interlocked.Increment(ref probed);
                    return Task.FromResult<HealthResponse?>(url == found
                        ? new HealthResponse("ok", DateTimeOffset.UtcNow, "test", server.ServerId, 5000) : null);
                });

            await main.Settings.ConnectCommand.ExecuteAsync(null);

            probed.Should().Be(254);
            main.Settings.LocalServerUrl.Should().Be(found);
            service.Settings.LocalServerUrl.Should().Be(found, "topilgan lokal avtomatik yoziladi");
            service.Settings.ServerUrl.Should().Be("http://192.0.2.20:5000", "global qoladi");
            server.Registered.Should().NotBeNull();
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Nothing_found_on_the_lan_leaves_only_the_global_address()
    {
        var (main, service, _, _) = await RestoreSetupAsync();
        try
        {
            main.Sync.Discovery = new Oylik.Data.Sync.ServerDiscovery(TimeProvider.System,
                () => [new("Ethernet", "Ethernet", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true,
                    [IPAddress.Parse("192.168.7.10")], true)],
                (_, _) => Task.FromResult<HealthResponse?>(null));

            await main.Settings.ConnectCommand.ExecuteAsync(null);

            main.Settings.LocalServerUrl.Should().BeEmpty();
            service.Settings.LocalServerUrl.Should().BeNull();
            service.Settings.ServerUrl.Should().Be("http://192.0.2.20:5000");
        }
        finally
        {
            main.Dispose();
            service.Dispose();
        }
    }
}
