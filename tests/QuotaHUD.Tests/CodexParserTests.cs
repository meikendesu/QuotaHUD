using QuotaHUD.Models;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Tests;

public class CodexParserTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "QuotaHUD_Codex_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParseLatestFromSessionsDirectory_SkipsNullPremiumBucketAndReadsCodexWindows()
    {
        var subDir = Path.Combine(_tempDir, "2026", "12", "24");
        Directory.CreateDirectory(subDir);
        var file = Path.Combine(subDir, "rollout-2026-12-24T15-00-00.jsonl");

        var lines = new[]
        {
            """{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"codex","primary":{"used_percent":31.0,"window_minutes":300,"resets_at":1798114834},"secondary":{"used_percent":100.0,"window_minutes":10080,"resets_at":1798367736},"plan_type":"plus"}}}""",
            """{"type":"event_msg","payload":{"type":"token_count","rate_limits":{"limit_id":"premium","primary":null,"secondary":null,"plan_type":"plus"}}}"""
        };
        File.WriteAllLines(file, lines);

        var snapshot = CodexQuotaParser.ParseLatestFromSessionsDirectory(_tempDir, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal("Plus", snapshot.PlanBadge);
        Assert.Equal("本地日志", snapshot.SourceNote);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal("5H", snapshot.Windows[0].Label);
        Assert.Equal(69.0, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798114834), snapshot.Windows[0].ResetsAt);
        Assert.Equal("7D", snapshot.Windows[1].Label);
        Assert.Equal(0.0, snapshot.Windows[1].RemainingPercent, precision: 1);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798367736), snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public void ParseAppServerRateLimitsResponse_ParsesCamelCaseRpcPayload()
    {
        const string rpcResponse = """
        {
          "jsonrpc": "2.0",
          "id": 2,
          "result": {
            "rateLimits": {
              "limitId": "codex",
              "planType": "pro",
              "primary": {
                "usedPercent": 18.5,
                "windowDurationMins": 300,
                "resetsAt": 1798120000
              },
              "secondary": {
                "usedPercent": 42.0,
                "windowDurationMins": 10080,
                "resetsAt": 1798500000
              }
            }
          }
        }
        """;

        var snapshot = CodexQuotaParser.ParseAppServerRpcResponse(rpcResponse, DateTimeOffset.UtcNow);

        Assert.NotNull(snapshot);
        Assert.Equal(ProviderState.Ok, snapshot!.State);
        Assert.Equal("Pro", snapshot.PlanBadge);
        Assert.Equal("实时 RPC", snapshot.SourceNote);
        Assert.Equal(81.5, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(58.0, snapshot.Windows[1].RemainingPercent, precision: 1);
    }

    [Fact]
    public void ParseLatestFromSessionsDirectory_ReturnsUnconfigured_WhenDirectoryMissing()
    {
        var snapshot = CodexQuotaParser.ParseLatestFromSessionsDirectory(Path.Combine(_tempDir, "missing"), DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Unconfigured, snapshot.State);
    }
}
