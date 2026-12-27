using System.Net;
using System.Text;
using QuotaHUD.Models;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Tests;

public class WorkBuddyParserTests
{
    [Fact]
    public void ParseResourceSummaryJson_ExtractsDirectCreditTotalsAndPlan()
    {
        const string json = """
        {
          "code": 0,
          "msg": "ok",
          "data": {
            "creditsTotal": 2000,
            "creditsRemaining": 1240,
            "creditsUsed": 760,
            "planName": "Pro 月付版",
            "isPaidUser": true
          }
        }
        """;

        var snapshot = WorkBuddyQuotaParser.ParseResourceSummaryJson(json, DateTimeOffset.UtcNow, "workbuddy.cn");

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.NotNull(snapshot.Credits);
        Assert.Equal(1240, snapshot.Credits!.Remaining);
        Assert.Equal(2000, snapshot.Credits.Total);
        Assert.Equal(760, snapshot.Credits.Used);
        Assert.Equal(62.0, snapshot.Credits.RemainingPercent!.Value, precision: 1);
        Assert.Equal("Pro 月付版", snapshot.PlanBadge);
    }

    [Fact]
    public void ParseResourceSummaryJson_AggregatesCreditGroupsWhenTopLevelTotalsAbsent()
    {
        const string json = """
        {
          "code": 0,
          "data": {
            "IsPaidUser": false,
            "CreditGroups": [
              { "PackageCode": "plan_base", "CycleTotalCapacity": 500, "CycleRemainCapacity": 320 },
              { "PackageCode": "benefit", "CycleTotalCapacity": 200, "CycleRemainCapacity": 150 }
            ]
          }
        }
        """;

        var snapshot = WorkBuddyQuotaParser.ParseResourceSummaryJson(json, DateTimeOffset.UtcNow, "workbuddy.cn");

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.NotNull(snapshot.Credits);
        Assert.Equal(470, snapshot.Credits!.Remaining);
        Assert.Equal(700, snapshot.Credits.Total);
        Assert.Equal("Free", snapshot.PlanBadge);
        Assert.Contains("320", snapshot.Credits.BreakdownSummary);
    }

    [Fact]
    public async Task Provider_SendsCookieHeader_WhenAuthInputLooksLikeCookie()
    {
        var handler = new DeepSeekParserTests.StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":0,"data":{"creditsTotal":500,"creditsRemaining":400}}""", Encoding.UTF8, "application/json")
        });

        var provider = new WorkBuddyQuotaProvider(
            new HttpClient(handler),
            () => new WorkBuddyProviderConfig(WorkBuddyAuthMode.OfficialSession, "session_id=abc; uid=999", "999", null, null));

        var snapshot = await provider.FetchAsync(CancellationToken.None);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.NotNull(handler.LastRequest);
        Assert.True(handler.LastRequest!.Headers.Contains("Cookie"));
        Assert.True(handler.LastRequest.Headers.Contains("X-Account-Uid"));
    }

    [Fact]
    public async Task Provider_SupportsLocalGatewayMode()
    {
        var handler = new DeepSeekParserTests.StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"balance": 888, "total": 1000}""", Encoding.UTF8, "application/json")
        });

        var provider = new WorkBuddyQuotaProvider(
            new HttpClient(handler),
            () => new WorkBuddyProviderConfig(WorkBuddyAuthMode.LocalGateway, null, null, "http://127.0.0.1:8080/v1/balance", "gw-key"));

        var snapshot = await provider.FetchAsync(CancellationToken.None);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal(888, snapshot.Credits!.Remaining);
        Assert.Equal(1000, snapshot.Credits.Total);
        Assert.Equal("本地网关", snapshot.SourceNote);
    }

    [Fact]
    public void ParseResourceSummaryJson_ParsesRealWorkBuddyChinaPayloadWithTotalCreditsAsRemaining()
    {
        const string json = """
        {
          "code": 0,
          "msg": "OK",
          "data": {
            "TotalCredits": "1661.95000344",
            "SubscriptionPackageName": "体验版",
            "IsPaidUser": false,
            "CreditGroups": [
              { "Kind": "plan_base", "Name": "套餐基础积分", "CycleTotalCapacity": "500", "CycleRemainCapacity": "478.06", "CycleUsedCapacity": "21.94" },
              { "Kind": "plan_bonus", "Name": "套餐赠送积分", "CycleTotalCapacity": "0", "CycleRemainCapacity": "0", "CycleUsedCapacity": "0" },
              { "Kind": "addon", "Name": "购买积分", "CycleTotalCapacity": "0", "CycleRemainCapacity": "0", "CycleUsedCapacity": "0" },
              { "Kind": "benefit", "Name": "平台奖励积分", "CycleTotalCapacity": "7500", "CycleRemainCapacity": "1183.89", "CycleUsedCapacity": "6316.11" },
              { "Kind": "model_exclusive", "Name": "模型专属积分", "CycleTotalCapacity": "0", "CycleRemainCapacity": "0", "CycleUsedCapacity": "0" }
            ]
          }
        }
        """;

        var snapshot = WorkBuddyQuotaParser.ParseResourceSummaryJson(json, DateTimeOffset.UtcNow, "workbuddy.cn");

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.Equal("体验版", snapshot.PlanBadge);
        Assert.NotNull(snapshot.Credits);
        Assert.Equal(1661.95, snapshot.Credits!.Remaining, precision: 2);
        Assert.Equal(8000, snapshot.Credits.Total, precision: 1);
        Assert.Equal("套餐 478 · 奖励 1,184", snapshot.Credits.BreakdownSummary);
    }

    [Fact]
    public async Task Provider_RetriesInstalledBrowserUserAgents_OnSessionUaMismatch401()
    {
        var seenUserAgents = new List<string>();
        var handler = new DeepSeekParserTests.StubHttpHandler(req =>
        {
            var ua = req.Headers.TryGetValues("User-Agent", out var vals) ? string.Join(" ", vals) : "";
            seenUserAgents.Add(ua);

            if (ua.Contains("Edg/160", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"code":0,"data":{"TotalCredits":"1661.95","SubscriptionPackageName":"体验版"}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"error":"invalid_token","error_description":"session expired or invalid"}""", Encoding.UTF8, "application/json")
            };
        });

        var provider = new WorkBuddyQuotaProvider(
            new HttpClient(handler),
            () => new WorkBuddyProviderConfig(WorkBuddyAuthMode.OfficialSession, "session=abc; session_2=def", null, null, null),
            () => ["Mozilla/5.0 Chrome/134.0.0.0", "Mozilla/5.0 Chrome/160.0.0.0 Edg/160.0.0.0"]);

        var first = await provider.FetchAsync(CancellationToken.None);
        Assert.Equal(ProviderState.Ok, first.State);
        Assert.Equal(1661.95, first.Credits!.Remaining, precision: 2);
        Assert.Equal(2, seenUserAgents.Count);

        // Second call should reuse the winning User-Agent immediately (only 1 request).
        var second = await provider.FetchAsync(CancellationToken.None);
        Assert.Equal(ProviderState.Ok, second.State);
        Assert.Equal(3, seenUserAgents.Count);
    }
}
