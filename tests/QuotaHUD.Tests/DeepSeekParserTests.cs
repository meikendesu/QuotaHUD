using System.Net;
using System.Text;
using QuotaHUD.Models;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Tests;

public class DeepSeekParserTests
{
    [Fact]
    public void ParseBalanceJson_PrefersCnyAndExtractsBreakdown()
    {
        const string json = """
        {
          "is_available": true,
          "balance_infos": [
            {
              "currency": "USD",
              "total_balance": "1.00",
              "granted_balance": "0.00",
              "topped_up_balance": "1.00"
            },
            {
              "currency": "CNY",
              "total_balance": "48.20",
              "granted_balance": "8.20",
              "topped_up_balance": "40.00"
            }
          ]
        }
        """;

        var snapshot = DeepSeekQuotaParser.ParseBalanceJson(json, DateTimeOffset.UtcNow);

        Assert.Equal(ProviderState.Ok, snapshot.State);
        Assert.NotNull(snapshot.Balance);
        Assert.Equal("CNY", snapshot.Balance!.Currency);
        Assert.Equal("¥", snapshot.Balance.CurrencySymbol);
        Assert.Equal(48.20m, snapshot.Balance.TotalBalance);
        Assert.Equal(8.20m, snapshot.Balance.GrantedBalance);
        Assert.Equal(40.00m, snapshot.Balance.ToppedUpBalance);
        Assert.True(snapshot.Balance.IsAvailable);
    }

    [Fact]
    public async Task Provider_ReturnsFriendlyError_OnHttp401()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"error":"invalid_api_key"}""", Encoding.UTF8, "application/json")
        });
        var provider = new DeepSeekQuotaProvider(
            new HttpClient(handler),
            () => "sk-bad-key");

        var snapshot = await provider.FetchAsync(CancellationToken.None);

        Assert.Equal(ProviderState.Error, snapshot.State);
        Assert.Contains("401", snapshot.StatusMessage);
    }

    [Fact]
    public async Task Provider_ReturnsUnconfigured_WhenNoKeyProvided()
    {
        var provider = new DeepSeekQuotaProvider(
            new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            () => null);

        var snapshot = await provider.FetchAsync(CancellationToken.None);

        Assert.Equal(ProviderState.Unconfigured, snapshot.State);
    }

    internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(responder(request));
        }
    }
}
