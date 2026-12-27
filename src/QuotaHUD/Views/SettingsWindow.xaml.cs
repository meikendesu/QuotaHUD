using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using QuotaHUD.Models;
using QuotaHUD.Services;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _working;
    private readonly HttpClient _httpClient;
    private bool _clearDeepSeekKey;

    public event Action<AppSettings>? SettingsSaved;
    public event Action? ResetPositionRequested;

    public SettingsWindow(AppSettings currentSettings, HttpClient httpClient)
    {
        InitializeComponent();
        _working = currentSettings.Clone();
        _httpClient = httpClient;

        PopulateFields();
    }

    private void PopulateFields()
    {
        AgyPathBox.Text = _working.AgyCliPath ?? "";
        var detectedAgy = AntigravityQuotaProvider.ResolveAgyPath(_working.AgyCliPath);
        AgyStatusLabel.Text = detectedAgy is not null
            ? $"已自动检测到 agy: {detectedAgy}"
            : "当前未检测到 agy CLI（请运行官方安装命令并执行 agy 完成一次登录）";

        CodexPathBox.Text = _working.CodexCliPath ?? "";
        CodexSessionsBox.Text = _working.CodexSessionsPath ?? "";
        var detectedCodex = CodexQuotaProvider.ResolveCodexCliPath(_working.CodexCliPath);
        CodexStatusLabel.Text = detectedCodex is not null
            ? $"已自动检测到 codex.exe: {detectedCodex}"
            : "未检测到 codex.exe，将自动从 ~/.codex/sessions 读取本地日志快照";

        var hasSavedDs = !string.IsNullOrWhiteSpace(DpapiProtector.Unprotect(_working.DeepSeekApiKeyProtected));
        var hasEnvDs = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));
        DeepSeekKeyHint.Text = hasSavedDs
            ? "已加密保存 DEEPSEEK_API_KEY（如需更换请直接输入新密钥，留空保持不变）"
            : hasEnvDs
                ? "已检测到环境变量 DEEPSEEK_API_KEY（此处可留空或输入独立密钥覆盖）"
                : "DEEPSEEK_API_KEY（留空则自动尝试环境变量 DEEPSEEK_API_KEY）";

        WbOfficialRadio.IsChecked = _working.WorkBuddyMode == WorkBuddyAuthMode.OfficialSession;
        WbGatewayRadio.IsChecked = _working.WorkBuddyMode == WorkBuddyAuthMode.LocalGateway;
        UpdateWorkBuddyPanels();

        var hasSavedWb = !string.IsNullOrWhiteSpace(DpapiProtector.Unprotect(_working.WorkBuddyAuthTokenProtected));
        if (hasSavedWb)
        {
            WbTokenHint.Text = "已加密保存 WorkBuddy 授权（如需更换请直接粘贴新 Token/Cookie，留空保持不变）";
        }

        WbUidBox.Text = _working.WorkBuddyAccountUid ?? "";
        WbGatewayUrlBox.Text = _working.WorkBuddyGatewayUrl ?? "http://127.0.0.1:8000/v1/balance";

        PollSecondsBox.Text = Math.Max(15, _working.AntigravityPollSeconds).ToString();
        OpacitySlider.Value = Math.Clamp(_working.PillOpacity, 0.6, 1.0);
        AutoStartCheck.IsChecked = _working.AutoStart || AutoStartService.IsEnabled();
    }

    private AppSettings BuildUpdatedSettings()
    {
        var updated = _working.Clone();
        updated.AgyCliPath = NullIfWhiteSpace(AgyPathBox.Text);
        updated.CodexCliPath = NullIfWhiteSpace(CodexPathBox.Text);
        updated.CodexSessionsPath = NullIfWhiteSpace(CodexSessionsBox.Text);

        if (_clearDeepSeekKey)
        {
            updated.DeepSeekApiKeyProtected = null;
        }
        else if (!string.IsNullOrWhiteSpace(DeepSeekKeyBox.Password))
        {
            updated.DeepSeekApiKeyProtected = DpapiProtector.Protect(DeepSeekKeyBox.Password.Trim());
        }

        updated.WorkBuddyMode = WbGatewayRadio.IsChecked == true
            ? WorkBuddyAuthMode.LocalGateway
            : WorkBuddyAuthMode.OfficialSession;

        if (!string.IsNullOrWhiteSpace(WbTokenBox.Password))
        {
            updated.WorkBuddyAuthTokenProtected = DpapiProtector.Protect(WbTokenBox.Password.Trim());
        }

        updated.WorkBuddyAccountUid = NullIfWhiteSpace(WbUidBox.Text);
        updated.WorkBuddyGatewayUrl = NullIfWhiteSpace(WbGatewayUrlBox.Text);

        if (!string.IsNullOrWhiteSpace(WbGatewayKeyBox.Password))
        {
            updated.WorkBuddyGatewayKeyProtected = DpapiProtector.Protect(WbGatewayKeyBox.Password.Trim());
        }

        if (int.TryParse(PollSecondsBox.Text.Trim(), out var secs))
        {
            secs = Math.Clamp(secs, 15, 3600);
            updated.AntigravityPollSeconds = secs;
            updated.CodexPollSeconds = secs;
            updated.DeepSeekPollSeconds = Math.Max(secs, 60);
            updated.WorkBuddyPollSeconds = Math.Max(secs, 60);
        }

        updated.PillOpacity = Math.Clamp(OpacitySlider.Value, 0.6, 1.0);
        updated.AutoStart = AutoStartCheck.IsChecked == true;
        return updated;
    }

    private void OnWorkBuddyModeChanged(object sender, RoutedEventArgs e) => UpdateWorkBuddyPanels();

    private void UpdateWorkBuddyPanels()
    {
        if (WbOfficialPanel is null || WbGatewayPanel is null)
        {
            return;
        }

        var isGateway = WbGatewayRadio.IsChecked == true;
        WbOfficialPanel.Visibility = isGateway ? Visibility.Collapsed : Visibility.Visible;
        WbGatewayPanel.Visibility = isGateway ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCopyAgyInstallClick(object sender, RoutedEventArgs e)
    {
        const string cmd = "irm https://antigravity.google/cli/install.ps1 | iex";
        System.Windows.Clipboard.SetText(cmd);
        AgyTestResult.Text = "已复制官方 PowerShell 安装命令，请在终端粘贴执行后运行 agy 登录。";
    }

    private void OnClearDeepSeekKeyClick(object sender, RoutedEventArgs e)
    {
        _clearDeepSeekKey = true;
        DeepSeekKeyBox.Clear();
        DeepSeekKeyHint.Text = "已标记清除本地保存的密钥（点击“保存并刷新”生效）";
    }

    private void OnOpenWorkBuddySiteClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(WorkBuddyQuotaProvider.OfficialPlansPageUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser errors.
        }
    }

    private async void OnTestAntigravityClick(object sender, RoutedEventArgs e)
    {
        AgyTestResult.Text = "正在测试 agy usage --json ...";
        var draft = BuildUpdatedSettings();
        var provider = new AntigravityQuotaProvider(() => draft.AgyCliPath);
        var res = await provider.FetchAsync(CancellationToken.None);
        AgyTestResult.Text = res.State == ProviderState.Ok
            ? $"连接成功 ({res.PlanBadge ?? "Antigravity"}): " + string.Join(" | ", res.Windows.Select(w => $"{w.Label} {w.ClampedRemainingPercent:0.#}%"))
            : $"{res.State}: {res.StatusMessage}";
    }

    private async void OnTestCodexClick(object sender, RoutedEventArgs e)
    {
        CodexTestResult.Text = "正在测试 Codex 额度读取...";
        var draft = BuildUpdatedSettings();
        using var provider = new CodexQuotaProvider(() => draft.CodexCliPath, () => draft.CodexSessionsPath);
        var res = await provider.FetchAsync(CancellationToken.None);
        CodexTestResult.Text = res.State == ProviderState.Ok
            ? $"读取成功 [{res.SourceNote}]: " + string.Join(" | ", res.Windows.Select(w => $"{w.Label} 剩 {w.ClampedRemainingPercent:0.#}%"))
            : $"{res.State}: {res.StatusMessage}";
    }

    private async void OnTestDeepSeekClick(object sender, RoutedEventArgs e)
    {
        DeepSeekTestResult.Text = "正在查询 DeepSeek 余额...";
        var draft = BuildUpdatedSettings();
        var key = DpapiProtector.Unprotect(draft.DeepSeekApiKeyProtected)
                  ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        var provider = new DeepSeekQuotaProvider(_httpClient, () => key);
        var res = await provider.FetchAsync(CancellationToken.None);
        DeepSeekTestResult.Text = res.State == ProviderState.Ok && res.Balance is not null
            ? $"连接成功: 总余额 {res.Balance.CurrencySymbol}{res.Balance.TotalBalance:N2}（充值 {res.Balance.ToppedUpBalance:N2} / 赠金 {res.Balance.GrantedBalance:N2}）"
            : $"{res.State}: {res.StatusMessage}";
    }

    private async void OnTestWorkBuddyClick(object sender, RoutedEventArgs e)
    {
        WorkBuddyTestResult.Text = "正在查询 WorkBuddy 积分...";
        var draft = BuildUpdatedSettings();
        var provider = new WorkBuddyQuotaProvider(_httpClient, () => new WorkBuddyProviderConfig(
            draft.WorkBuddyMode,
            DpapiProtector.Unprotect(draft.WorkBuddyAuthTokenProtected),
            draft.WorkBuddyAccountUid,
            draft.WorkBuddyGatewayUrl,
            DpapiProtector.Unprotect(draft.WorkBuddyGatewayKeyProtected)));
        var res = await provider.FetchAsync(CancellationToken.None);
        WorkBuddyTestResult.Text = res.State == ProviderState.Ok && res.Credits is not null
            ? $"连接成功 [{res.PlanBadge ?? res.SourceNote}]: 剩余 {res.Credits.Remaining:N2} 积分" + (string.IsNullOrWhiteSpace(res.Credits.BreakdownSummary) ? "" : $"（{res.Credits.BreakdownSummary}）")
            : $"{res.State}: {res.StatusMessage}";
    }

    private void OnResetPosClick(object sender, RoutedEventArgs e) => ResetPositionRequested?.Invoke();

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var updated = BuildUpdatedSettings();
        SettingsSaved?.Invoke(updated);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private static string? NullIfWhiteSpace(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
