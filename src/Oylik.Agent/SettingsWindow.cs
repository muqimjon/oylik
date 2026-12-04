using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oylik.Data;
using Oylik.Data.Agent;
using Oylik.Desktop.Resources;
using Serilog;

namespace Oylik.Agent;

/// <summary>
/// Bosqich 4 (reja #2): tray «Sozlamalar…» oynasi — desktop shart emas. Ikki bo'lim: Server (faqat mavjud o'rnatmaga
/// ulanish — JOIN; yangi ro'yxatdan o'tish agentda yo'q) va Terminal (manzil, parol, ☑ o'qilsin, ☑ tasdiq → Tekshirish/Saqlash).
/// Mantiq — <see cref="AgentSettingsModel"/> (UI'siz, testlanadi); bu oyna faqat maydonlar va matnlar. Har saqlashdan keyin
/// <paramref name="saved"/> chaqiriladi — worker darhol tick qiladi, agent yangi sozlama bilan ishlaydi.
/// </summary>
public sealed class SettingsWindow : Window
{
    private const string PasswordPlaceholder = "********";

    private readonly AgentSettingsModel _model;
    private readonly Action _saved;
    private readonly UiLanguage? _language;
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Server
    private readonly TextBlock _serverState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _localUrl = new() { Watermark = "http://192.168.1.10:5000" };
    private readonly TextBox _globalUrl = new() { Watermark = "https://oylik.example.uz" };
    private readonly TextBox _mainId = new() { Watermark = "00000000-0000-0000-0000-000000000000" };
    private readonly TextBox _code = new() { MaxLength = 6, Watermark = "123456" };
    private readonly Button _join = new() { HorizontalAlignment = HorizontalAlignment.Left };
    /// <summary>JOIN'siz manzil to'g'rilash — faqat ulangan agentda yoqiq.</summary>
    private readonly Button _saveUrls = new() { IsEnabled = false };
    private readonly TextBlock _serverMessage = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    // Terminal
    private readonly TextBox _terminalUrl = new() { Watermark = "192.168.1.2" };
    private readonly TextBox _terminalPassword = new() { PasswordChar = '•' };
    private readonly CheckBox _terminalEnabled = new();
    private readonly CheckBox _terminalConfirm = new();
    private readonly Button _test = new();
    private readonly Button _save = new();
    private readonly TextBlock _terminalMessage = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

    private readonly Button _close = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly TextBlock _loading = new() { Opacity = 0.7 };

    /// <param name="language">Snapshot uchun: bazadagi til o'rniga shu til. null — bazadagi (desktop tanlagan) til.</param>
    public SettingsWindow(AgentStore store, Action saved, UiLanguage? language = null)
    {
        _saved = saved;
        _language = language;
        _model = new AgentSettingsModel(store, log: m => Log.Information("{Message}", m));
        Title = Strings.AgentSettingsTitle;
        Width = 520;
        MinWidth = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        _join.Click += async (_, _) => await GuardAsync(JoinAsync);
        _saveUrls.Click += async (_, _) => await GuardAsync(SaveServerUrlsAsync);
        _test.Click += async (_, _) => await GuardAsync(TestTerminalAsync);
        _save.Click += async (_, _) => await GuardAsync(SaveTerminalAsync);
        _close.Click += (_, _) => Close();
        Opened += async (_, _) => await GuardAsync(LoadAsync);

        _loading.Text = Strings.AgentSettingsLoading;
        _body.Children.Add(_loading);
        Content = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(16, 10, 16, 14), Child = _body },
        };
    }

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 };

    private static StackPanel Field(string label, Control input) => new()
    {
        Spacing = 3,
        Children = { new TextBlock { Text = label, FontSize = 12 }, input },
    };

    private static TabItem Section(string tab, string title, params Control[] children)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap } },
        };
        foreach (var c in children)
            panel.Children.Add(c);
        return new TabItem { Header = tab, Content = panel, FontSize = 14 };
    }

    /// <summary>Ikki bo'lim — ikki varaq (oyna ekranga sig'sin): «Server» va «Terminal»; pastda «Yopish».</summary>
    private void BuildLayout()
    {
        _body.Children.Clear();
        _join.Content = Strings.JoinButton;
        _saveUrls.Content = Strings.SaveServerAddresses;
        _test.Content = Strings.TerminalTest;
        _save.Content = Strings.TerminalSave;
        _close.Content = Strings.AgentStatusClose;
        _terminalEnabled.Content = new TextBlock { Text = Strings.TerminalEnabledLabel, TextWrapping = TextWrapping.Wrap };
        _terminalConfirm.Content = new TextBlock { Text = Strings.TerminalRequireConfirmLabel, TextWrapping = TextWrapping.Wrap };

        var tabs = new TabControl();
        tabs.Items.Add(Section(Strings.AgentTabServer, Strings.AgentSettingsServerSection,
            Hint(Strings.AgentSettingsServerHint),
            _serverState,
            Field(Strings.LocalServerUrl, _localUrl),
            Field(Strings.GlobalServerUrl, _globalUrl),
            Field(Strings.JoinInstallationIdLabel, _mainId),
            Field(Strings.JoinCodeLabel, _code),
            Hint(Strings.AgentJoinCodeHint),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _join, _saveUrls } },
            Hint(Strings.AgentServerUrlsHint),
            _serverMessage));
        tabs.Items.Add(Section(Strings.AgentTabTerminal, Strings.TerminalSection,
            Hint(Strings.AgentSettingsTerminalHint),
            Field(Strings.TerminalUrlLabel, _terminalUrl),
            Field(Strings.TerminalPasswordLabel, _terminalPassword),
            Hint(Strings.AgentTerminalPasswordKept),
            _terminalEnabled,
            _terminalConfirm,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _test, _save } },
            _terminalMessage));
        // Server ulangan bo'lsa odatda terminal sozlanadi — o'sha varaq ochiq.
        tabs.SelectedIndex = _model.Current is { ServerConfigured: true, ApiKeyUnreadable: false } ? 1 : 0;

        _body.Children.Add(tabs);
        _body.Children.Add(_close);
    }

    /// <summary>Baza o'qilib maydonlar to'ldirildi (yoki xato chiqdi) — snapshot shuni kutadi.</summary>
    public Task SettingsLoaded => _loaded.Task;

    /// <summary>Snapshot uchun: 0 — Server, 1 — Terminal varag'i.</summary>
    public void SelectTab(int index)
    {
        if (_body.Children.OfType<TabControl>().FirstOrDefault() is { } tabs)
            tabs.SelectedIndex = index;
    }

    private async Task LoadAsync()
    {
        try
        {
            var s = await _model.LoadAsync();
            Strings.SetLanguage(_language ?? UiLanguages.Parse(s.Language));
            BuildLayout();
            Title = Strings.AgentSettingsTitle;
            Apply(s);
        }
        finally
        {
            _loaded.TrySetResult();
        }
    }

    /// <summary>Bazadagi holatni maydonlarga (parol ko'rsatilmaydi — faqat «bor» belgisi).</summary>
    private void Apply(AgentSettingsSnapshot s)
    {
        _localUrl.Text = s.LocalServerUrl ?? "";
        _globalUrl.Text = s.GlobalServerUrl ?? "";
        _serverState.Text = s.ApiKeyUnreadable ? Strings.AgentApiKeyUnreadable
            : s.ServerConfigured ? Strings.AgentServerJoined(s.InstallationId.ToString())
            : Strings.AgentServerNotJoined;
        _saveUrls.IsEnabled = s.ServerConfigured; // hali JOIN qilinmagan — avval ulanish
        _terminalUrl.Text = s.TerminalUrl ?? "";
        _terminalPassword.Text = s.TerminalHasPassword ? PasswordPlaceholder : "";
        _terminalEnabled.IsChecked = s.TerminalEnabled;
        _terminalConfirm.IsChecked = s.TerminalRequireConfirm;
    }

    /// <summary>Parol maydoni o'zgarmagan (yulduzchalar) yoki bo'sh — null: model bazadagisini ishlatadi.</summary>
    private string? EnteredPassword()
    {
        var text = _terminalPassword.Text ?? "";
        return text.Length == 0 || text == PasswordPlaceholder ? null : text;
    }

    private async Task JoinAsync()
    {
        _serverMessage.Text = Strings.AgentJoining;
        SetBusy(true);
        try
        {
            var r = await _model.JoinAsync(_localUrl.Text, _globalUrl.Text, _mainId.Text, _code.Text);
            if (r.Outcome == AgentJoinOutcome.DifferentServer && await ConfirmSwitchAsync())
                r = await _model.JoinAsync(_localUrl.Text, _globalUrl.Text, _mainId.Text, _code.Text, switchConfirmed: true);
            _serverMessage.Text = r.Outcome switch
            {
                AgentJoinOutcome.Joined => $"{Strings.JoinedInstallation(r.TabelBase)} {Strings.AgentSettingsSaved}{FoundSuffix(r.FoundLocalUrl)}",
                AgentJoinOutcome.TwoServers => Strings.AgentTwoServers,
                AgentJoinOutcome.DifferentServer => Strings.AgentServerNotJoined, // tasdiq rad etildi — hech narsa o'zgarmadi
                AgentJoinOutcome.ServerIdMissing => Strings.AgentServerIdMissing,
                AgentJoinOutcome.UrlRequired => Strings.ServerUrlRequired,
                AgentJoinOutcome.UrlInvalid => Strings.ServerUrlInvalid,
                AgentJoinOutcome.InstallationIdInvalid => Strings.JoinInstallationIdInvalid,
                AgentJoinOutcome.CodeRequired => Strings.JoinCodeRequired,
                AgentJoinOutcome.CodeWrong => Strings.JoinCodeWrong,
                AgentJoinOutcome.CodeUsed => Strings.JoinCodeUsed,
                AgentJoinOutcome.CodeExpired => Strings.JoinCodeExpired,
                AgentJoinOutcome.TooManyAttempts => Strings.JoinTooManyAttempts,
                _ => Strings.ServerUnreachable(r.Error ?? ""),
            };
            if (r.Ok)
            {
                _code.Text = "";
                _mainId.Text = "";
                if (_model.Current is { } s)
                    Apply(s);
                _saved();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Manzil o'zgardi (IP/domen), kalit o'sha — JOIN'siz saqlash.</summary>
    private async Task SaveServerUrlsAsync()
    {
        _serverMessage.Text = Strings.AgentServerUrlsChecking;
        SetBusy(true);
        try
        {
            var r = await _model.SaveServerUrlsAsync(_localUrl.Text, _globalUrl.Text);
            if (r.Outcome == AgentUrlsOutcome.DifferentServer)
            {
                if (!await ConfirmSwitchAsync())
                {
                    _serverMessage.Text = Strings.AgentServerUrlsSavedNot;
                    return;
                }
                await _model.SwitchServerAsync(r.ServerId, _localUrl.Text, _globalUrl.Text);
                _serverMessage.Text = Strings.AgentServerSwitched;
                if (_model.Current is { } sw)
                    Apply(sw);
                _saved();
                return;
            }
            _serverMessage.Text = r.Outcome switch
            {
                AgentUrlsOutcome.Saved => Strings.AgentServerUrlsSaved + FoundSuffix(r.FoundLocalUrl),
                AgentUrlsOutcome.TwoServers => Strings.AgentTwoServers,
                AgentUrlsOutcome.ServerIdMissing => Strings.AgentServerIdMissing,
                AgentUrlsOutcome.NotJoined => Strings.AgentServerUrlsNotJoined,
                AgentUrlsOutcome.KeyUnreadable => Strings.AgentApiKeyUnreadable,
                AgentUrlsOutcome.UrlRequired => Strings.ServerUrlRequired,
                AgentUrlsOutcome.UrlInvalid => Strings.ServerUrlInvalid,
                _ => Strings.ServerUnreachable(r.Error ?? ""),
            };
            if (r.Ok)
            {
                if (_model.Current is { } s)
                    Apply(s);
                _saved();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string FoundSuffix(string? foundLocalUrl) => foundLocalUrl is null ? "" : " " + Strings.AgentLocalUrlFound(foundLocalUrl);

    /// <summary>
    /// 6.1: «Shu serverga o'tilsinmi? Ulanish kaliti bekor bo'ladi…» — STANDART tugma «Yo'q» (Enter/Esc = rad etish).
    /// </summary>
    private async Task<bool> ConfirmSwitchAsync()
    {
        var yes = new Button { Content = Strings.Yes, MinWidth = 90 };
        var no = new Button { Content = Strings.No, MinWidth = 90, IsDefault = true, IsCancel = true };
        var dialog = new Window
        {
            Title = Strings.AgentSettingsTitle,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Padding = new Thickness(16),
                Child = new StackPanel
                {
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock { Text = Strings.AgentSwitchServerConfirm, TextWrapping = TextWrapping.Wrap },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } },
                    },
                },
            },
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => no.Focus();
        return await dialog.ShowDialog<bool?>(this) == true;
    }

    private async Task TestTerminalAsync()
    {
        _terminalMessage.Text = Strings.AgentTerminalBusy;
        SetBusy(true);
        try
        {
            var r = await _model.TestTerminalAsync(_terminalUrl.Text, EnteredPassword());
            _terminalMessage.Text = TerminalText(r, ok: Strings.TerminalTestOk(r.Info?.Model ?? "", r.Info?.Firmware ?? ""));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task SaveTerminalAsync()
    {
        _terminalMessage.Text = Strings.AgentTerminalBusy;
        SetBusy(true);
        try
        {
            var r = await _model.SaveTerminalAsync(_terminalUrl.Text, EnteredPassword(),
                _terminalEnabled.IsChecked == true, _terminalConfirm.IsChecked == true);
            _terminalMessage.Text = TerminalText(r, ok: $"{Strings.TerminalSaved} {Strings.AgentSettingsSaved}");
            if (r.Ok)
            {
                if (_model.Current is { } s)
                    Apply(s);
                _saved();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string TerminalText(AgentTerminalResult r, string ok) => r.Outcome switch
    {
        AgentTerminalOutcome.Ok => ok,
        AgentTerminalOutcome.UrlRequired => Strings.TerminalUrlRequired,
        AgentTerminalOutcome.PasswordRequired => Strings.TerminalPasswordRequired,
        _ => r.Error ?? "",
    };

    private void SetBusy(bool busy)
    {
        _join.IsEnabled = !busy;
        _saveUrls.IsEnabled = !busy && _model.Current is { ServerConfigured: true };
        _test.IsEnabled = !busy;
        _save.IsEnabled = !busy;
    }

    /// <summary>UI hodisasidagi kutilmagan xato oynani/agentni yiqitmasin — logga va xabar qatoriga.</summary>
    private async Task GuardAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Sozlamalar oynasi xatosi");
            var text = Strings.AgentLastError(ex.Message);
            if (_body.Children.Contains(_loading))
                _loading.Text = text;
            else
                _terminalMessage.Text = text;
            SetBusy(false);
        }
    }
}
