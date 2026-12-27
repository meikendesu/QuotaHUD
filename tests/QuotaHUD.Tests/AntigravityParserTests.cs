using QuotaHUD.Models;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Tests;

public class AntigravityParserTests
{
    [Fact]
    public void ParseUsageJson_ExtractsGeminiAndThirdPartyWindows_AndIgnoresDisabled()
    {
        const string json = """
        {
          "plan": "Google AI Ultra",
          "buckets": [
            {
              "group": "gemini",
              "window": "5h",
              "remaining_fraction": 0.842,
              "reset_time": "2026-12-24T12:00:00Z",
              "disabled": false
            },
            {
              "group": "gemini",
              "window": "weekly",
              "remaining_fraction": 0.615,
              "reset_time": "2026-12-29T00:00:00Z",
              "disabled": false
            },
            {
              "group": "3p",
              "window": "5h",
              "remaining_fraction": 0.50,
              "reset_time": "2026-12-24T13:00:00Z",
              "disabled": false
            },
            {
              "group": "legacy",
              "window": "weekly",
              "remaining_fraction": 0.0,
              "disabled": true
            }
          ]
        }
        """;

        var snapshot = AntigravityQuotaParser.ParseUsageJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal("Ultra", snapshot.PlanBadge);
        Assert.Equal(3, snapshot.Windows.Count);
        Assert.Equal("Gemini 5H", snapshot.Windows[0].Label);
        Assert.Equal(84.2, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero), snapshot.Windows[0].ResetsAt);
        Assert.Equal("Gemini 7D", snapshot.Windows[1].Label);
        Assert.Equal(61.5, snapshot.Windows[1].RemainingPercent, precision: 1);
        Assert.Equal("3P 5H", snapshot.Windows[2].Label);
        Assert.Equal(50.0, snapshot.Windows[2].RemainingPercent, precision: 1);
    }

    [Fact]
    public void ParseUsageJson_HandlesCamelCaseKeyedObjectSchema()
    {
        const string json = """
        {
          "tier": "Google AI Pro",
          "quotas": {
            "gemini-5h": { "remainingFraction": 0.33, "resetTime": "2026-12-24T10:30:00Z" },
            "gemini-weekly": { "remainingFraction": 0.77, "resetTime": "2026-12-30T00:00:00Z" }
          }
        }
        """;

        var snapshot = AntigravityQuotaParser.ParseUsageJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal("Pro", snapshot.PlanBadge);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(33.0, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(77.0, snapshot.Windows[1].RemainingPercent, precision: 1);
    }

    [Fact]
    public void ParseUsageJson_SupportsGoogleAiPlusWeeklyOnlyPlan()
    {
        const string json = """
        {
          "plan": "Google AI Plus",
          "buckets": [
            {
              "group": "starter",
              "window": "5h",
              "remaining_fraction": 0.0,
              "disabled": true
            },
            {
              "group": "starter",
              "window": "weekly",
              "remaining_fraction": 0.725,
              "reset_time": "2026-12-31T00:00:00Z",
              "disabled": false
            }
          ]
        }
        """;

        var snapshot = AntigravityQuotaParser.ParseUsageJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal("Google AI", snapshot.DisplayName);
        Assert.Equal("Plus", snapshot.PlanBadge);
        Assert.Single(snapshot.Windows);
        Assert.Equal("Gemini 7D", snapshot.Windows[0].Label);
        Assert.Equal(72.5, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(HealthLevel.Healthy, snapshot.HealthLevel);
    }

    [Fact]
    public void ParseUsageJson_SupportsNestedAccountTierForGoogleAiProAndProTrial()
    {
        const string proJson = """
        {
          "account": {
            "tier": "Google AI Pro"
          },
          "buckets": [
            { "group": "3p", "window": "weekly", "remaining_fraction": 0.40 },
            { "group": "gemini", "window": "weekly", "remaining_fraction": 0.80 },
            { "group": "gemini", "window": "5h", "remaining_fraction": 0.90 },
            { "group": "3p", "window": "5h", "remaining_fraction": 0.55 }
          ]
        }
        """;

        var pro = AntigravityQuotaParser.ParseUsageJson(proJson, DateTimeOffset.UtcNow);
        Assert.Equal("Pro", pro.PlanBadge);
        Assert.Equal(4, pro.Windows.Count);
        Assert.Equal("Gemini 5H", pro.Windows[0].Label);
        Assert.Equal("Gemini 7D", pro.Windows[1].Label);
        Assert.Equal("3P 5H", pro.Windows[2].Label);
        Assert.Equal("3P 7D", pro.Windows[3].Label);

        const string trialJson = """
        {
          "plan_name": "Google AI Pro Trial",
          "buckets": [
            { "group": "gemini", "window": "5h", "remaining_fraction": 0.60 }
          ]
        }
        """;

        var trial = AntigravityQuotaParser.ParseUsageJson(trialJson, DateTimeOffset.UtcNow);
        Assert.Equal("Pro Trial", trial.PlanBadge);
    }

    [Fact]
    public void ParseUsageJson_PreservesUltraMultiplierAndStarterFreeBadge()
    {
        const string ultra20x = """
        {
          "plan": "Google AI Ultra 20x",
          "buckets": [
            { "group": "gemini", "window": "5h", "remaining_fraction": 0.95 }
          ]
        }
        """;

        var ultra = AntigravityQuotaParser.ParseUsageJson(ultra20x, DateTimeOffset.UtcNow);
        Assert.Equal("Ultra 20x", ultra.PlanBadge);

        const string starterJson = """
        {
          "plan": "Antigravity Starter Quota",
          "buckets": [
            { "window": "weekly", "remaining_fraction": 0.50 }
          ]
        }
        """;

        var starter = AntigravityQuotaParser.ParseUsageJson(starterJson, DateTimeOffset.UtcNow);
        Assert.Equal("Free", starter.PlanBadge);
        Assert.Equal("Gemini 7D", starter.Windows[0].Label);
    }

    [Fact]
    public void ParseUsageJson_ParsesRealAgy164CommandDataGroupsPayload()
    {
        const string json = """
        {
          "conversation_id": "",
          "status": "SUCCESS",
          "response": "Gemini Models\tWeekly Limit Remaining\t51%\t2026-12-24T22:58:03Z\n",
          "command": {
            "name": "usage",
            "data": {
              "description": "Within each group, models share a weekly limit and a 5-hour limit.",
              "groups": [
                {
                  "name": "Gemini Models",
                  "buckets": [
                    {
                      "id": "gemini-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": 0.5091872811317444,
                      "reset_time": "2026-12-24T22:58:03Z"
                    },
                    {
                      "id": "gemini-5h",
                      "name": "Five Hour Limit Remaining",
                      "window": "5h",
                      "remaining_fraction": 0.7456148266792297,
                      "reset_time": "2026-12-24T10:12:39Z"
                    }
                  ]
                },
                {
                  "name": "Claude and GPT models",
                  "buckets": [
                    {
                      "id": "3p-weekly",
                      "name": "Weekly Limit Remaining",
                      "window": "weekly",
                      "remaining_fraction": 1
                    },
                    {
                      "id": "3p-5h",
                      "name": "Five Hour Limit Remaining",
                      "window": "5h",
                      "remaining_fraction": 1
                    }
                  ]
                }
              ]
            }
          }
        }
        """;

        var snapshot = AntigravityQuotaParser.ParseUsageJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal(4, snapshot.Windows.Count);
        Assert.Equal("Gemini 5H", snapshot.Windows[0].Label);
        Assert.Equal(74.6, snapshot.Windows[0].RemainingPercent, precision: 1);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 10, 12, 39, TimeSpan.Zero), snapshot.Windows[0].ResetsAt);
        Assert.Equal("Gemini 7D", snapshot.Windows[1].Label);
        Assert.Equal(50.9, snapshot.Windows[1].RemainingPercent, precision: 1);
        Assert.Equal("3P 5H", snapshot.Windows[2].Label);
        Assert.Equal(100.0, snapshot.Windows[2].RemainingPercent, precision: 1);
        Assert.Equal("3P 7D", snapshot.Windows[3].Label);
        Assert.Equal(100.0, snapshot.Windows[3].RemainingPercent, precision: 1);
        Assert.Equal(50.9, snapshot.TightestRemainingPercent!.Value, precision: 1);
    }

    [Fact]
    public void ParseUsageJson_ReturnsError_WhenJsonInvalid()
    {
        var snapshot = AntigravityQuotaParser.ParseUsageJson("not-json", DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Error, snapshot.State);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.StatusMessage));
    }
}
