using QuotaHUD.Models;
using QuotaHUD.ViewModels;

namespace QuotaHUD.Tests;

public class MainViewModelPillTests
{
    [Fact]
    public void AntigravityCard_ExposesPrimaryGemini5hAnd7dInPillWindows()
    {
        var vm = new MainViewModel();
        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.Antigravity,
            "Google AI",
            ProviderState.Ok,
            PlanBadge: "Ultra",
            Windows:
            [
                new QuotaWindow("Gemini 5H", 74.6, DateTimeOffset.UtcNow.AddHours(2), "Gemini"),
                new QuotaWindow("Gemini 7D", 50.9, DateTimeOffset.UtcNow.AddHours(14), "Gemini"),
                new QuotaWindow("3P 5H", 100.0, null, "3P"),
                new QuotaWindow("3P 7D", 100.0, null, "3P")
            ],
            UpdatedAt: DateTimeOffset.UtcNow));

        Assert.True(vm.Antigravity.HasPillWindows);
        Assert.Equal(2, vm.Antigravity.PillWindows.Count);
        Assert.Equal("5H", vm.Antigravity.PillWindows[0].ShortLabel);
        Assert.Equal("75%", vm.Antigravity.PillWindows[0].PercentText);
        Assert.Equal("7D", vm.Antigravity.PillWindows[1].ShortLabel);
        Assert.Equal("51%", vm.Antigravity.PillWindows[1].PercentText);
    }

    [Fact]
    public void AntigravityPlusCard_ExposesWeeklyOnlyInPillWindows()
    {
        var vm = new MainViewModel();
        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.Antigravity,
            "Google AI",
            ProviderState.Ok,
            PlanBadge: "Plus",
            Windows: [new QuotaWindow("Gemini 7D", 72.5, DateTimeOffset.UtcNow.AddDays(3), "Gemini")],
            UpdatedAt: DateTimeOffset.UtcNow));

        Assert.True(vm.Antigravity.HasPillWindows);
        Assert.Single(vm.Antigravity.PillWindows);
        Assert.Equal("7D", vm.Antigravity.PillWindows[0].ShortLabel);
        Assert.Equal("73%", vm.Antigravity.PillWindows[0].PercentText);
    }

    [Fact]
    public void CodexCard_Exposes5hAnd7dInPillWindows()
    {
        var vm = new MainViewModel();
        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            PlanBadge: "Plus",
            Windows:
            [
                new QuotaWindow("5H", 69.0, DateTimeOffset.UtcNow.AddHours(4), "Codex"),
                new QuotaWindow("7D", 0.0, DateTimeOffset.UtcNow.AddDays(3), "Codex")
            ],
            UpdatedAt: DateTimeOffset.UtcNow));

        Assert.True(vm.Codex.HasPillWindows);
        Assert.Equal(2, vm.Codex.PillWindows.Count);
        Assert.Equal("5H", vm.Codex.PillWindows[0].ShortLabel);
        Assert.Equal("69%", vm.Codex.PillWindows[0].PercentText);
        Assert.Equal("7D", vm.Codex.PillWindows[1].ShortLabel);
        Assert.Equal("0%", vm.Codex.PillWindows[1].PercentText);
        Assert.Same(StatusBrushHelper.Critical, vm.Codex.PillWindows[1].TextBrush);
    }

    [Fact]
    public void DeepSeekAndWorkBuddyCards_DisplayValueDirectlyWithoutProgressBars()
    {
        var vm = new MainViewModel();
        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.DeepSeek,
            "DeepSeek Harness",
            ProviderState.Ok,
            Balance: new BalanceInfo("CNY", 48.20m, 8.20m, 40.00m, true),
            UpdatedAt: DateTimeOffset.UtcNow));

        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.WorkBuddy,
            "WorkBuddy 中国版",
            ProviderState.Ok,
            Credits: new CreditsInfo(1240, 2000, 760, "Pro", "套餐 1,000 · 奖励 240"),
            UpdatedAt: DateTimeOffset.UtcNow));

        Assert.False(vm.DeepSeek.HasPillWindows);
        Assert.False(vm.DeepSeek.ShowSingleBar);
        Assert.Equal("¥48.20", vm.DeepSeek.PillValue);

        Assert.False(vm.WorkBuddy.HasPillWindows);
        Assert.False(vm.WorkBuddy.ShowSingleBar);
        Assert.Equal("1,240分", vm.WorkBuddy.PillValue);
    }
}
