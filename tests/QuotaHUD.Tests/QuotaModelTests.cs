using QuotaHUD.Models;

namespace QuotaHUD.Tests;

public class QuotaModelTests
{
    [Fact]
    public void FormatCountdown_ReturnsDaysAndHours_WhenOver24Hours()
    {
        var now = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.FromHours(8));
        var window = new QuotaWindow("7D", 64.5, now.AddDays(3).AddHours(5).AddMinutes(20));

        Assert.Equal("3d 5h", window.FormatCountdown(now));
    }

    [Fact]
    public void FormatCountdown_ReturnsHoursAndMinutes_WhenUnder24Hours()
    {
        var now = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.FromHours(8));
        var window = new QuotaWindow("5H", 42.0, now.AddHours(2).AddMinutes(14));

        Assert.Equal("2h 14m", window.FormatCountdown(now));
    }

    [Fact]
    public void FormatCountdown_ReturnsMinutes_WhenUnderOneHour()
    {
        var now = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.FromHours(8));
        var window = new QuotaWindow("5H", 12.0, now.AddMinutes(9).AddSeconds(10));

        Assert.Equal("10m", window.FormatCountdown(now));
    }

    [Fact]
    public void FormatCountdown_ReturnsResetLabel_WhenInPast()
    {
        var now = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.FromHours(8));
        var window = new QuotaWindow("5H", 0.0, now.AddSeconds(-5));

        Assert.Equal("已重置", window.FormatCountdown(now));
    }

    [Fact]
    public void QuotaSnapshot_ComputesTightestWindowAndHealthLevel()
    {
        var healthy = new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            Windows: [new QuotaWindow("5H", 72), new QuotaWindow("7D", 55)]);

        var warning = new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            Windows: [new QuotaWindow("5H", 80), new QuotaWindow("7D", 28)]);

        var critical = new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            Windows: [new QuotaWindow("5H", 69), new QuotaWindow("7D", 0)]);

        Assert.Equal(55, healthy.TightestRemainingPercent);
        Assert.Equal(HealthLevel.Healthy, healthy.HealthLevel);
        Assert.Equal(HealthLevel.Warning, warning.HealthLevel);
        Assert.Equal(0, critical.TightestRemainingPercent);
        Assert.Equal(HealthLevel.Critical, critical.HealthLevel);
    }

    [Fact]
    public void QuotaSnapshot_ComputesDeepSeekBalanceHealthLevel()
    {
        var ok = new QuotaSnapshot(
            ProviderKind.DeepSeek,
            "DeepSeek Harness",
            ProviderState.Ok,
            Balance: new BalanceInfo("CNY", 48.20m, 8.20m, 40.00m, true));

        var low = new QuotaSnapshot(
            ProviderKind.DeepSeek,
            "DeepSeek Harness",
            ProviderState.Ok,
            Balance: new BalanceInfo("CNY", 6.50m, 0m, 6.50m, true));

        var empty = new QuotaSnapshot(
            ProviderKind.DeepSeek,
            "DeepSeek Harness",
            ProviderState.Ok,
            Balance: new BalanceInfo("CNY", 0m, 0m, 0m, false));

        Assert.Equal(HealthLevel.Healthy, ok.HealthLevel);
        Assert.Equal(HealthLevel.Warning, low.HealthLevel);
        Assert.Equal(HealthLevel.Critical, empty.HealthLevel);
    }
}
