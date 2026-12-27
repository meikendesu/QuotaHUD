using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using QuotaHUD.Models;

namespace QuotaHUD.Services.Providers;

public static class DeepSeekQuotaParser
{
    public static QuotaSnapshot ParseBalanceJson(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var isAvailable = root.TryGetProperty("is_available", out var availProp) &&
                              availProp.ValueKind == JsonValueKind.True;

            if (!root.TryGetProperty("balance_infos", out var infos) || infos.ValueKind != JsonValueKind.Array || infos.GetArrayLength() == 0)
            {
                return new QuotaSnapshot(
                    ProviderKind.DeepSeek,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                    ProviderState.Error,
                    SourceNote: "官方 API",
                    StatusMessage: "DeepSeek 余额返回中缺少 balance_infos");
            }

            JsonElement? chosen = null;
            foreach (var item in infos.EnumerateArray())
            {
                if (chosen is null)
                {
                    chosen = item;
                }

                if (item.TryGetProperty("currency", out var curr) &&
                    string.Equals(curr.GetString(), "CNY", StringComparison.OrdinalIgnoreCase))
                {
                    chosen = item;
                    break;
                }
            }

            var selected = chosen!.Value;
            var currency = selected.TryGetProperty("currency", out var cProp) ? (cProp.GetString() ?? "CNY") : "CNY";
            var total = ParseDecimal(selected, "total_balance");
            var granted = ParseDecimal(selected, "granted_balance");
            var toppedUp = ParseDecimal(selected, "topped_up_balance");

            return new QuotaSnapshot(
                ProviderKind.DeepSeek,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                ProviderState.Ok,
                PlanBadge: currency.ToUpperInvariant(),
                SourceNote: "官方 API",
                Balance: new BalanceInfo(currency, total, granted, toppedUp, isAvailable),
                UpdatedAt: now);
        }
        catch (JsonException ex)
        {
            return new QuotaSnapshot(
                ProviderKind.DeepSeek,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                ProviderState.Error,
                SourceNote: "官方 API",
                StatusMessage: $"余额 JSON 解析失败: {ex.Message}");
        }
    }

    private static decimal ParseDecimal(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop))
        {
            return 0m;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var dec))
        {
            return dec;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0m;
    }
}

public sealed class DeepSeekQuotaProvider(HttpClient httpClient, Func<string?> apiKeyResolver) : IQuotaProvider
{
    private const string Endpoint = "https://api.deepseek.com/user/balance";

    public ProviderKind Kind => ProviderKind.DeepSeek;

    public async Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var apiKey = apiKeyResolver();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new QuotaSnapshot(
                ProviderKind.DeepSeek,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                ProviderState.Unconfigured,
                SourceNote: "官方 API",
                StatusMessage: "请在设置中填写 DEEPSEEK_API_KEY（或设置环境变量）");
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await httpClient.SendAsync(req, timeoutCts.Token);
            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new QuotaSnapshot(
                    ProviderKind.DeepSeek,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                    ProviderState.Error,
                    SourceNote: "官方 API",
                    StatusMessage: "API Key 无效或已过期 (HTTP 401)");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new QuotaSnapshot(
                    ProviderKind.DeepSeek,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                    ProviderState.Error,
                    SourceNote: "官方 API",
                    StatusMessage: $"接口返回异常 (HTTP {(int)resp.StatusCode})");
            }

            return DeepSeekQuotaParser.ParseBalanceJson(body, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new QuotaSnapshot(
                ProviderKind.DeepSeek,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                ProviderState.Error,
                SourceNote: "官方 API",
                StatusMessage: "DeepSeek 余额请求超时");
        }
        catch (Exception ex)
        {
            return new QuotaSnapshot(
                ProviderKind.DeepSeek,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.DeepSeek),
                ProviderState.Error,
                SourceNote: "官方 API",
                StatusMessage: $"网络错误: {ex.Message}");
        }
    }
}
