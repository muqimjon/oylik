using System.Net;
using System.Net.Http.Json;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Data.Sqlite;
using Oylik.Contracts;
using Oylik.Data;
using Oylik.Desktop.Resources;
using Oylik.Desktop.Services;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Tests;

/// <summary>
/// Bosqich 5 (reja-zanjir C): desktop terminalga ulanmaydi — holat serverdan (agent yozgan), buyruqlar server orqali.
/// Server — soxta HTTP (buyruqlarni xotirada saqlaydi, «agent» test ichida bajaradi).
/// </summary>
public sealed class TerminalViaServerTests : IAsyncLifetime
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "oylik-terminal-tests-" + Guid.NewGuid().ToString("N"));
    private AppPaths _paths = null!;
    private PayrollService _service = null!;
    private readonly FakeServer _server = new();
    private readonly ScriptedDialogs _dialogs = new();
    private MainWindowViewModel _main = null!;

    private static readonly Guid Agent1 = Guid.NewGuid(), Agent2 = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        _paths = new AppPaths(_home);
        _paths.EnsureCreated();
        _service = new PayrollService(_paths, TimeProvider.System);
        await _service.InitializeAsync(dailyBackup: false);
        await _service.SaveServerConnectionAsync("http://oylik.test", null, SecretProtector.Protect("test-api-key"));
        _main = new MainWindowViewModel(_service, _paths, _dialogs) { NoSync = true };
        _main.Sync.Http = new HttpClient(_server);
        await _main.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        _main.Dispose();
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    private static TerminalStatusDto Status(Guid agent, string name, bool online, params int[] faced) =>
        new(online, "DS-" + name, "192.168.1.64", "DS-K1T343MX", online ? null : "Terminal javob bermadi", DateTimeOffset.UtcNow,
            faced.Length, faced, name, "0.5.0", DateTimeOffset.UtcNow, agent);

    private static TerminalService Service(FakeServer server, TimeSpan? poll = null)
    {
        var connection = new Oylik.Data.Sync.ServerConnection("http://oylik.test", null, "k", TimeProvider.System, _ => new HttpClient(server));
        return new TerminalService(() => connection) { PollInterval = poll ?? TimeSpan.FromMilliseconds(20) };
    }

    [Fact]
    public async Task Status_comes_from_the_server_and_faces_are_the_union_of_all_terminals()
    {
        _server.Statuses = [Status(Agent1, "1-zavod", true, 1, 2), Status(Agent2, "2-zavod", false, 2, 5)];
        var terminal = Service(_server);
        terminal.IsEnabled.Should().BeFalse("hali o'qilmagan");

        await terminal.RefreshAsync();

        terminal.IsEnabled.Should().BeTrue();
        terminal.HasManyTerminals.Should().BeTrue();
        terminal.IsConnected.Should().BeFalse("2-zavod aloqasiz");
        terminal.FacedTabels.Should().BeEquivalentTo([1, 2, 5]);
        terminal.StatusText.Should().Be(Strings.TerminalSummary(2, 1));
        _server.Requests.Should().Equal("GET /api/terminal/status");
    }

    [Fact]
    public async Task Run_waits_for_the_agent_result_and_failures_become_errors()
    {
        var terminal = Service(_server);
        var employee = Guid.NewGuid();
        _server.OnCreated = c => _server.Finish(c.Id, TerminalCommandStatus.Done, result: [0xFF, 0xD8, 1, 0xFF, 0xD9]);

        var done = await terminal.RunAsync(new(TerminalCommandType.CaptureFace, employee, TargetAgentId: Agent2), TimeSpan.FromSeconds(10));
        done.Status.Should().Be(TerminalCommandStatus.Done);
        done.ResultBase64.Should().NotBeNull();
        _server.Created.Single().Should().Match<CreateTerminalCommandRequest>(r => r.EmployeeId == employee && r.TargetAgentId == Agent2);

        _server.OnCreated = c => _server.Finish(c.Id, TerminalCommandStatus.Failed, error: "Yuz topilmadi");
        var failed = () => terminal.RunAsync(new(TerminalCommandType.CaptureFace, employee), TimeSpan.FromSeconds(10));
        (await failed.Should().ThrowAsync<TerminalCommandException>()).WithMessage("Yuz topilmadi");

        _server.OnCreated = null; // agent javob bermaydi
        var silent = () => terminal.RunAsync(new(TerminalCommandType.PushAll), TimeSpan.FromMilliseconds(150));
        (await silent.Should().ThrowAsync<TerminalCommandException>()).WithMessage(Strings.TerminalCommandTimeout);
    }

    [Fact]
    public async Task Without_a_server_commands_say_connect_first()
    {
        var terminal = new TerminalService(() => null);
        await terminal.RefreshAsync(); // jim
        var send = () => terminal.SendAsync(new(TerminalCommandType.PushAll));
        (await send.Should().ThrowAsync<InvalidOperationException>()).WithMessage(Strings.TerminalNoServer);
    }

    [AvaloniaFact]
    public async Task Employee_face_indicator_follows_the_terminal_status()
    {
        await _service.CreateEmployeeAsync("Нодир", 0, null, null);
        var nodir = _service.Employees.Single();
        _main.Terminal.Apply([Status(Agent1, "1-zavod", true, nodir.TabelNo)]);
        _main.Employees.Load();
        var row = _main.Employees.Rows.Single();
        row.TerminalEnabled.Should().BeTrue();
        row.HasFace.Should().BeTrue();

        _main.Terminal.Apply([Status(Agent1, "1-zavod", true)]);
        _main.Employees.Load();
        _main.Employees.Rows.Single().HasFace.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Settings_card_sends_push_all_to_every_terminal_and_wipe_only_after_confirmation()
    {
        _server.Statuses = [Status(Agent1, "1-zavod", true), Status(Agent2, "2-zavod", true)];
        await _main.Terminal.RefreshAsync();
        _main.Settings.Load();
        _main.Settings.TerminalRows.Select(r => r.Title).Should().HaveCount(2);

        _dialogs.Choices.Enqueue(2); // «Hammasiga»
        await _main.Settings.PushAllTerminalCommand.ExecuteAsync(null);
        _server.Created.Select(c => (c.Type, c.TargetAgentId)).Should().Equal(
            (TerminalCommandType.PushAll, Agent1), (TerminalCommandType.PushAll, Agent2));
        _main.Settings.TerminalMessage.Should().Be(Strings.TerminalCommandSent);
        _main.Settings.TerminalCommands.Should().HaveCount(2);

        _server.Created.Clear();
        _dialogs.Confirm = false;
        await _main.Settings.WipeTerminalCommand.ExecuteAsync(null);
        _server.Created.Should().BeEmpty("tasdiqlanmadi");

        _dialogs.Confirm = true;
        _dialogs.Choices.Enqueue(1); // 2-zavod (o'chirishda «Hammasiga» yo'q)
        await _main.Settings.WipeTerminalCommand.ExecuteAsync(null);
        _server.Created.Should().ContainSingle().Which.Should().Be(new CreateTerminalCommandRequest(TerminalCommandType.WipeUsers, TargetAgentId: Agent2));

        _server.Created.Clear();
        _main.Settings.TerminalRequireConfirm = true;
        _dialogs.Choices.Enqueue(0);
        await _main.Settings.ApplyTerminalModeCommand.ExecuteAsync(null);
        var mode = _server.Created.Single();
        mode.Type.Should().Be(TerminalCommandType.SetMode);
        Encoding.UTF8.GetString(Convert.FromBase64String(mode.PayloadBase64!)).Should().Be("true");
        mode.TargetAgentId.Should().Be(Agent1);
    }

    [AvaloniaFact]
    public async Task Single_terminal_needs_no_choice_and_deleting_an_employee_removes_it_from_the_terminal()
    {
        _server.Statuses = [Status(Agent1, "1-zavod", true)];
        await _main.Terminal.RefreshAsync();
        _main.Settings.Load();
        await _main.Settings.PushAllTerminalCommand.ExecuteAsync(null);
        _server.Created.Should().ContainSingle().Which.TargetAgentId.Should().BeNull("bitta terminal — tanlovsiz");
        _dialogs.ChooseCalls.Should().Be(0);

        _server.Created.Clear();
        var id = Guid.NewGuid();
        await FaceEnroll.DeleteFromTerminalsAsync(_main, id);
        _server.Created.Should().ContainSingle().Which.Should().Be(new CreateTerminalCommandRequest(TerminalCommandType.DeleteUser, id));
    }

    [AvaloniaFact]
    public async Task Mode_checkbox_shows_the_terminal_mode_unless_the_user_changed_it()
    {
        _server.Statuses = [Status(Agent1, "1-zavod", true) with { RequireConfirm = null }];
        await _main.Terminal.RefreshAsync();
        _main.Settings.Load();
        _main.Settings.TerminalRequireConfirm.Should().BeFalse("noma'lum — o'chiq");
        _main.Settings.ApplyTerminalModeCommand.CanExecute(null).Should().BeTrue();

        _main.Terminal.Apply([Status(Agent1, "1-zavod", true) with { RequireConfirm = true }]);
        _main.Settings.TerminalRequireConfirm.Should().BeTrue("agent yozgan rejim");

        _main.Settings.TerminalRequireConfirm = false; // foydalanuvchi o'zgartirdi, hali qo'llamadi
        _main.Terminal.Apply([Status(Agent1, "1-zavod", true) with { RequireConfirm = true }]);
        _main.Settings.TerminalRequireConfirm.Should().BeFalse("qo'llanmagan tanlov holat yangilanishida yo'qolmaydi");

        await _main.Settings.ApplyTerminalModeCommand.ExecuteAsync(null);
        _main.Terminal.Apply([Status(Agent1, "1-zavod", true) with { RequireConfirm = false }]);
        _main.Settings.TerminalRequireConfirm.Should().BeFalse();
        _main.Terminal.Apply([Status(Agent1, "1-zavod", true) with { RequireConfirm = true }]);
        _main.Settings.TerminalRequireConfirm.Should().BeTrue("qo'llangandan keyin yana agent holati");

        SettingsViewModel.ModeOf([Status(Agent1, "a", true), Status(Agent2, "b", true) with { RequireConfirm = true }]).Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Without_terminal_status_the_card_says_install_the_agent()
    {
        _main.Settings.Load();
        _main.Terminal.IsEnabled.Should().BeFalse();
        await _main.Settings.PushAllTerminalCommand.ExecuteAsync(null);
        _main.Settings.TerminalMessage.Should().Be(Strings.TerminalNone);
        _server.Created.Should().BeEmpty();
    }

    // ---------- soxta server ----------

    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly Dictionary<Guid, TerminalCommandDto> _commands = [];
        public List<string> Requests { get; } = [];
        public List<CreateTerminalCommandRequest> Created { get; } = [];
        public List<TerminalStatusDto> Statuses { get; set; } = [];
        public Action<TerminalCommandDto>? OnCreated { get; set; }

        public void Finish(Guid id, TerminalCommandStatus status, byte[]? result = null, string? error = null)
        {
            lock (_commands)
                _commands[id] = _commands[id] with
                {
                    Status = status, Error = error, FinishedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                    ResultBase64 = result is null ? null : Convert.ToBase64String(result),
                };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == Api.Routes.Health)
                return Json(new HealthResponse("ok", DateTimeOffset.UtcNow, "test")); // 6.1 kimlik tekshiruvi (ID'siz eski server) — Requests'ga yozilmaydi
            lock (Requests)
                Requests.Add($"{request.Method} {path}");
            if (path == Api.Routes.TerminalStatus && request.Method == HttpMethod.Get)
                return Json(Statuses);
            if (path == Api.Routes.TerminalCommands && request.Method == HttpMethod.Post)
            {
                var req = (await request.Content!.ReadFromJsonAsync<CreateTerminalCommandRequest>(Api.Json, ct))!;
                var now = DateTimeOffset.UtcNow;
                var dto = new TerminalCommandDto(Guid.NewGuid(), req.Type, req.EmployeeId, TerminalCommandStatus.Pending, now,
                    UpdatedAt: now, TargetAgentId: req.TargetAgentId);
                lock (_commands)
                {
                    Created.Add(req);
                    _commands[dto.Id] = dto;
                }
                OnCreated?.Invoke(dto);
                return Json(dto with { Status = TerminalCommandStatus.Pending, ResultBase64 = null });
            }
            if (path == Api.Routes.TerminalCommands && request.Method == HttpMethod.Get)
            {
                lock (_commands)
                    return Json(_commands.Values.OrderBy(c => c.CreatedAt).ToList());
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: Api.Json) };
    }

    private sealed class ScriptedDialogs : IDialogs
    {
        public Queue<int> Choices { get; } = new();
        public bool Confirm { get; set; } = true;
        public int ChooseCalls { get; private set; }

        public Task<bool> ConfirmAsync(string message, string? yes = null, string? no = null, bool defaultNo = false) => Task.FromResult(Confirm);
        public Task MessageAsync(string title, string message) => Task.CompletedTask;
        public Task<int> ChooseAsync(string title, string message, params string[] options)
        {
            ChooseCalls++;
            return Task.FromResult(Choices.Count > 0 ? Choices.Dequeue() : -1);
        }
        public Task<string?> PickOpenExcelAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveExcelAsync(string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task ShowDialogAsync(Window dialog) => Task.CompletedTask;
        public Task<string[]?> PromptFieldsAsync(string title, string message, params (string Label, string Value, string? Watermark)[] fields) =>
            Task.FromResult<string[]?>(null);
        public Task<string?> PromptAsync(string title, string message, string? watermark = null) => Task.FromResult<string?>(null);
    }
}
