using System.Text;
using QuotaHUD.Models;
using QuotaHUD.Services;
using QuotaHUD.Services.Providers;
using QuotaHUD.ViewModels;

namespace QuotaHUD.Tests;

public class PerformanceOptimizationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "QuotaHUD_Perf_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void CodexTailReader_FindsRateLimitsNearEndOfMultiMegabyteFileWithoutReadingEntireFile()
    {
        Directory.CreateDirectory(_tempDir);
        var file = Path.Combine(_tempDir, "rollout-large.jsonl");

        // Write ~6 MB of filler lines followed by a single valid rate_limits entry near the end.
        using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read))
        using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            var filler = "{\"type\":\"event_msg\",\"payload\":{\"text\":\"" + new string('x', 4000) + "\"}}";
            for (var i = 0; i < 1500; i++)
            {
                sw.WriteLine(filler);
            }

            sw.WriteLine("""{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"codex","primary":{"used_percent":25.0,"window_minutes":300,"resets_at":1798114834},"secondary":{"used_percent":40.0,"window_minutes":10080,"resets_at":1798367736},"plan_type":"plus"}}}""");
            sw.WriteLine("""{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"premium","primary":null,"secondary":null,"plan_type":"plus"}}}""");
        }

        // Passing maxBytesToScan = 128 KB proves we do NOT need to read all 6 MB.
        var snapshot = CodexQuotaParser.ParseLatestFromJsonlFile(file, DateTimeOffset.UtcNow, maxBytesToScan: 128 * 1024);

        Assert.NotNull(snapshot);
        Assert.Equal(ProviderState.Ok, snapshot!.State);
        Assert.Equal(75.0, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(60.0, snapshot.Windows[1].RemainingPercent, precision: 1);
    }

    [Fact]
    public void ProviderCardViewModel_UpdatesWindowsInPlace_WithoutRebuildingObservableCollections()
    {
        var vm = new MainViewModel();
        var now = DateTimeOffset.UtcNow;

        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            PlanBadge: "Plus",
            Windows:
            [
                new QuotaWindow("5H", 70.0, now.AddHours(3), "Codex"),
                new QuotaWindow("7D", 50.0, now.AddDays(2), "Codex")
            ],
            UpdatedAt: now));

        var firstFlyoutItem = vm.Codex.Windows[0];
        var firstPillItem = vm.Codex.PillWindows[0];
        var collectionResetCount = 0;
        vm.Codex.Windows.CollectionChanged += (_, _) => collectionResetCount++;
        vm.Codex.PillWindows.CollectionChanged += (_, _) => collectionResetCount++;

        // Second update with same window count should mutate existing instances in-place.
        vm.UpdateSnapshot(new QuotaSnapshot(
            ProviderKind.Codex,
            "OpenAI Codex",
            ProviderState.Ok,
            PlanBadge: "Plus",
            Windows:
            [
                new QuotaWindow("5H", 64.0, now.AddHours(3), "Codex"),
                new QuotaWindow("7D", 48.0, now.AddDays(2), "Codex")
            ],
            UpdatedAt: now.AddSeconds(30)));

        Assert.Equal(0, collectionResetCount);
        Assert.Same(firstFlyoutItem, vm.Codex.Windows[0]);
        Assert.Same(firstPillItem, vm.Codex.PillWindows[0]);
        Assert.Equal(64.0, vm.Codex.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal("64%", vm.Codex.PillWindows[0].PercentText);
    }

    [Fact]
    public async Task QuotaCoordinator_RespectsPerProviderIntervalsAndBacksOffOnConsecutiveErrors()
    {
        var agCalls = 0;
        var dsCalls = 0;
        var failingDs = false;
        var fakeClock = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

        var agProvider = new StubProvider(ProviderKind.Antigravity, _ =>
        {
            agCalls++;
            return Task.FromResult(new QuotaSnapshot(ProviderKind.Antigravity, "Google AI", ProviderState.Ok,
                Windows: [new QuotaWindow("Gemini 5H", 80)], UpdatedAt: fakeClock));
        });

        var dsProvider = new StubProvider(ProviderKind.DeepSeek, _ =>
        {
            dsCalls++;
            if (failingDs)
            {
                return Task.FromResult(new QuotaSnapshot(ProviderKind.DeepSeek, "DeepSeek Harness", ProviderState.Error, StatusMessage: "timeout"));
            }

            return Task.FromResult(new QuotaSnapshot(ProviderKind.DeepSeek, "DeepSeek Harness", ProviderState.Ok,
                Balance: new BalanceInfo("CNY", 15m, 0m, 15m, true), UpdatedAt: fakeClock));
        });

        var coordinator = new QuotaCoordinator([agProvider, dsProvider], () => fakeClock);
        var intervals = new Dictionary<ProviderKind, TimeSpan>
        {
            [ProviderKind.Antigravity] = TimeSpan.FromSeconds(90),
            [ProviderKind.DeepSeek] = TimeSpan.FromSeconds(30)
        };

        // Initial due refresh runs both.
        await coordinator.RefreshDueAsync(intervals, CancellationToken.None);
        Assert.Equal(1, agCalls);
        Assert.Equal(1, dsCalls);

        // After 35s, only DeepSeek (30s interval) is due; Antigravity (90s) is skipped.
        fakeClock = fakeClock.AddSeconds(35);
        failingDs = true;
        await coordinator.RefreshDueAsync(intervals, CancellationToken.None);
        Assert.Equal(1, agCalls);
        Assert.Equal(2, dsCalls);

        // DeepSeek failed once -> backoff doubles its next wait to 60s, so at +35s it is skipped!
        fakeClock = fakeClock.AddSeconds(35);
        await coordinator.RefreshDueAsync(intervals, CancellationToken.None);
        Assert.Equal(1, agCalls);
        Assert.Equal(2, dsCalls);

        // At +95s from start (25s more -> 60s since failure), both are due again.
        fakeClock = fakeClock.AddSeconds(25);
        failingDs = false;
        await coordinator.RefreshDueAsync(intervals, CancellationToken.None);
        Assert.Equal(2, agCalls);
        Assert.Equal(3, dsCalls);
    }

    private sealed class StubProvider(ProviderKind kind, Func<CancellationToken, Task<QuotaSnapshot>> fn) : IQuotaProvider
    {
        public ProviderKind Kind => kind;
        public Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken) => fn(cancellationToken);
    }
}
