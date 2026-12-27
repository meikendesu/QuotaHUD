namespace QuotaHUD.Models;

public enum ProviderKind
{
    Antigravity,
    Codex,
    DeepSeek,
    WorkBuddy
}

public enum ProviderState
{
    Loading,
    Ok,
    Stale,
    Unconfigured,
    Error
}

public enum HealthLevel
{
    Neutral,
    Healthy,
    Warning,
    Critical
}

public sealed record QuotaWindow(
    string Label,
    double RemainingPercent,
    DateTimeOffset? ResetsAt = null,
    string? Group = null)
{
    public double ClampedRemainingPercent { get; } = Math.Clamp(RemainingPercent, 0.0, 100.0);

    public string FormatCountdown(DateTimeOffset now)
    {
        if (ResetsAt is null)
        {
            return "--";
        }

        var diff = ResetsAt.Value - now;
        if (diff <= TimeSpan.Zero)
        {
            return "已重置";
        }

        if (diff.TotalDays >= 1.0)
        {
            return $"{(int)diff.TotalDays}d {diff.Hours}h";
        }

        if (diff.TotalHours >= 1.0)
        {
            return $"{diff.Hours}h {diff.Minutes}m";
        }

        var minutes = Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes));
        return $"{minutes}m";
    }
}

public sealed record BalanceInfo(
    string Currency,
    decimal TotalBalance,
    decimal GrantedBalance,
    decimal ToppedUpBalance,
    bool IsAvailable)
{
    public string CurrencySymbol => Currency.ToUpperInvariant() switch
    {
        "CNY" or "RMB" => "¥",
        "USD" => "$",
        "EUR" => "€",
        _ => string.IsNullOrWhiteSpace(Currency) ? "" : Currency + " "
    };
}

public sealed record CreditsInfo(
    double Remaining,
    double Total,
    double Used,
    string? PlanName = null,
    string? BreakdownSummary = null)
{
    public double? RemainingPercent => Total > 0
        ? Math.Clamp(Remaining / Total * 100.0, 0.0, 100.0)
        : null;
}

public sealed record QuotaSnapshot(
    ProviderKind Provider,
    string DisplayName,
    ProviderState State,
    string? PlanBadge = null,
    string? SourceNote = null,
    string? StatusMessage = null,
    IReadOnlyList<QuotaWindow>? Windows = null,
    BalanceInfo? Balance = null,
    CreditsInfo? Credits = null,
    DateTimeOffset? UpdatedAt = null)
{
    public IReadOnlyList<QuotaWindow> Windows { get; init; } = Windows ?? [];

    public double? TightestRemainingPercent
    {
        get
        {
            if (Windows.Count > 0)
            {
                return Windows.Min(w => w.ClampedRemainingPercent);
            }

            if (Credits?.RemainingPercent is double pct)
            {
                return pct;
            }

            return null;
        }
    }

    public HealthLevel HealthLevel
    {
        get
        {
            if (State is ProviderState.Unconfigured or ProviderState.Loading)
            {
                return HealthLevel.Neutral;
            }

            if (State == ProviderState.Error && Windows.Count == 0 && Balance is null && Credits is null)
            {
                return HealthLevel.Critical;
            }

            if (Windows.Count > 0)
            {
                var tightest = TightestRemainingPercent!.Value;
                return tightest switch
                {
                    < 15.0 => HealthLevel.Critical,
                    <= 40.0 => HealthLevel.Warning,
                    _ => HealthLevel.Healthy
                };
            }

            if (Balance is not null)
            {
                if (!Balance.IsAvailable || Balance.TotalBalance <= 0m)
                {
                    return HealthLevel.Critical;
                }

                return Balance.TotalBalance < 10m ? HealthLevel.Warning : HealthLevel.Healthy;
            }

            if (Credits is not null)
            {
                if (Credits.RemainingPercent is double pct)
                {
                    return pct switch
                    {
                        < 15.0 => HealthLevel.Critical,
                        <= 40.0 => HealthLevel.Warning,
                        _ => HealthLevel.Healthy
                    };
                }

                if (Credits.Remaining <= 0)
                {
                    return HealthLevel.Critical;
                }

                return Credits.Remaining < 100 ? HealthLevel.Warning : HealthLevel.Healthy;
            }

            return HealthLevel.Neutral;
        }
    }

    public bool HasData => Windows.Count > 0 || Balance is not null || Credits is not null;

    public static QuotaSnapshot CreateLoading(ProviderKind kind) => new(
        kind,
        GetDefaultDisplayName(kind),
        ProviderState.Loading,
        StatusMessage: "正在同步...");

    public static string GetDefaultDisplayName(ProviderKind kind) => kind switch
    {
        ProviderKind.Antigravity => "Google AI",
        ProviderKind.Codex => "OpenAI Codex",
        ProviderKind.DeepSeek => "DeepSeek Harness",
        ProviderKind.WorkBuddy => "WorkBuddy 中国版",
        _ => kind.ToString()
    };
}
