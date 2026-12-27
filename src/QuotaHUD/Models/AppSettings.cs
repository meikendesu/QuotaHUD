namespace QuotaHUD.Models;

public enum WorkBuddyAuthMode
{
    OfficialSession,
    LocalGateway
}

public sealed class AppSettings
{
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public bool AutoStart { get; set; }
    public bool PillVisible { get; set; } = true;
    public double PillOpacity { get; set; } = 0.96;

    public int AntigravityPollSeconds { get; set; } = 60;
    public int CodexPollSeconds { get; set; } = 60;
    public int DeepSeekPollSeconds { get; set; } = 120;
    public int WorkBuddyPollSeconds { get; set; } = 120;

    public string? AgyCliPath { get; set; }
    public string? CodexCliPath { get; set; }
    public string? CodexSessionsPath { get; set; }

    public string? DeepSeekApiKeyProtected { get; set; }

    public WorkBuddyAuthMode WorkBuddyMode { get; set; } = WorkBuddyAuthMode.OfficialSession;
    public string? WorkBuddyAuthTokenProtected { get; set; }
    public string? WorkBuddyAccountUid { get; set; }
    public string? WorkBuddyGatewayUrl { get; set; }
    public string? WorkBuddyGatewayKeyProtected { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
