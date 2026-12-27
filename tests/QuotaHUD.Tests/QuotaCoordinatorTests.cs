using QuotaHUD.Models;
using QuotaHUD.Services;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Tests;

public class QuotaCoordinatorTests
{
    [Fact]
    public async Task RefreshAllAsync_PreservesLastKnownGoodAsStale_WhenSubsequentFetchFails()
    {
        var shouldFail = false;
        var fakeProvider = new DelegateQuotaProvider(ProviderKind.DeepSeek, _ =>
        {
            if (shouldFail)
            {
                return Task.FromResult(new QuotaSnapshot(
                    ProviderKind.DeepSeek,
                    "DeepSeek Harness",
                    ProviderState.Error,
                    StatusMessage: "请求超时"));
            }

            return Task.FromResult(new QuotaSnapshot(
                ProviderKind.DeepSeek,
                "DeepSeek Harness",
                ProviderState.Ok,
                Balance: new BalanceInfo("CNY", 35.50m, 5.50m, 30.00m, true),
                UpdatedAt: DateTimeOffset.UtcNow));
        });

        var coordinator = new QuotaCoordinator([fakeProvider]);

        await coordinator.RefreshAllAsync(force: true, CancellationToken.None);
        var first = coordinator.GetSnapshot(ProviderKind.DeepSeek);
        Assert.Equal(ProviderState.Ok, first.State);
        Assert.Equal(35.50m, first.Balance!.TotalBalance);

        shouldFail = true;
        await coordinator.RefreshAllAsync(force: true, CancellationToken.None);
        var second = coordinator.GetSnapshot(ProviderKind.DeepSeek);

        Assert.Equal(ProviderState.Stale, second.State);
        Assert.Equal(35.50m, second.Balance!.TotalBalance);
        Assert.Contains("请求超时", second.StatusMessage);
    }

    [Fact]
    public async Task RefreshStaleAsync_SkipsRecentlyUpdatedProviders()
    {
        var callCount = 0;
        var fakeProvider = new DelegateQuotaProvider(ProviderKind.Codex, _ =>
        {
            callCount++;
            return Task.FromResult(new QuotaSnapshot(
                ProviderKind.Codex,
                "OpenAI Codex",
                ProviderState.Ok,
                Windows: [new QuotaWindow("5H", 80)],
                UpdatedAt: DateTimeOffset.UtcNow));
        });

        var coordinator = new QuotaCoordinator([fakeProvider]);

        await coordinator.RefreshAllAsync(force: true, CancellationToken.None);
        await coordinator.RefreshStaleAsync(TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.Equal(1, callCount);
    }

    private sealed class DelegateQuotaProvider(
        ProviderKind kind,
        Func<CancellationToken, Task<QuotaSnapshot>> fetcher) : IQuotaProvider
    {
        public ProviderKind Kind => kind;
        public Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken) => fetcher(cancellationToken);
    }
}
