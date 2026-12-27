using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using QuotaHUD.Models;

namespace QuotaHUD.Services.Providers;

public sealed record WorkBuddyProviderConfig(
    WorkBuddyAuthMode Mode,
    string? AuthTokenOrCookie,
    string? AccountUid,
    string? GatewayUrl,
    string? GatewayKey);

public static class WorkBuddyQuotaParser
{
    public static QuotaSnapshot ParseResourceSummaryJson(string json, DateTimeOffset now, string sourceNote)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (TryGetInt(root, ["code", "errcode"], out var code) && code != 0)
            {
                var msg = GetString(root, ["msg", "message", "errmsg"]) ?? $"错误码 {code}";
                var authHint = code is 401 or 403 or 10001 or 10002
                    ? $"登录态已过期，请更新授权 ({msg})"
                    : $"接口返回错误: {msg}";

                return new QuotaSnapshot(
                    ProviderKind.WorkBuddy,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                    ProviderState.Error,
                    SourceNote: sourceNote,
                    StatusMessage: authHint);
            }

            var data = TryGetPropertyIgnoreCase(root, "data", out var dataElem) && dataElem.ValueKind == JsonValueKind.Object
                ? dataElem
                : root;

            var hasRemain = TryGetDouble(data, ["creditsRemaining", "remainCredits", "remainingCredits", "remaining_credits", "remaining", "balance", "availCredits"], out var remain);
            // In real workbuddy.cn responses, PascalCase "TotalCredits" holds total *available/remaining* credits across packages.
            double wbTotalCredits = 0;
            var hasWorkBuddyTotalCredits = TryGetPropertyExact(data, "TotalCredits", out var wbTotalElem) && TryParseDoubleElement(wbTotalElem, out wbTotalCredits);
            var hasExplicitTotal = TryGetDouble(data, ["creditsTotal", "total_credits", "total"], out var total);
            var hasUsed = TryGetDouble(data, ["creditsUsed", "usedCredits", "used_credits", "used"], out var used);

            double groupTotal = 0;
            double groupRemain = 0;
            double groupUsed = 0;
            var hasGroupMetrics = false;
            string? breakdown = null;

            if (TryGetPropertyIgnoreCase(data, "CreditGroups", out var groups) ||
                TryGetPropertyIgnoreCase(data, "Packages", out groups) ||
                TryGetPropertyIgnoreCase(data, "packages", out groups))
            {
                if (groups.ValueKind == JsonValueKind.Array)
                {
                    var parts = new List<string>();
                    foreach (var g in groups.EnumerateArray())
                    {
                        if (g.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        var hasGT = TryGetDouble(g, ["CycleTotalCapacity", "totalCapacity", "total"], out var gt);
                        var hasGR = TryGetDouble(g, ["CycleRemainCapacity", "remainCapacity", "remaining", "remain"], out var gr);
                        var hasGU = TryGetDouble(g, ["CycleUsedCapacity", "usedCapacity", "used"], out var gu);

                        if (hasGT || hasGR)
                        {
                            hasGroupMetrics = true;
                            groupTotal += gt;
                            groupRemain += gr;
                            groupUsed += hasGU ? gu : Math.Max(0, gt - gr);
                        }

                        if (gr <= 0.0001 && gt <= 0.0001)
                        {
                            continue;
                        }

                        var pkgCode = GetString(g, ["Kind", "kind", "PackageCode", "packageCode", "type", "Name", "name"]);
                        if (!string.IsNullOrWhiteSpace(pkgCode))
                        {
                            var label = pkgCode.ToLowerInvariant() switch
                            {
                                "plan_base" => "套餐",
                                "plan_bonus" => "赠额",
                                "addon" => "购买",
                                "benefit" => "奖励",
                                "model_exclusive" => "专属",
                                _ => pkgCode
                            };
                            parts.Add($"{label} {gr:N0}");
                        }
                    }

                    if (parts.Count > 0)
                    {
                        breakdown = string.Join(" · ", parts.Take(3));
                    }
                }
            }

            if (hasWorkBuddyTotalCredits)
            {
                if (!hasRemain)
                {
                    remain = wbTotalCredits;
                    hasRemain = true;
                }

                if (!hasExplicitTotal && hasGroupMetrics && groupTotal > 0)
                {
                    total = groupTotal;
                    hasExplicitTotal = true;
                }
            }

            if (hasGroupMetrics)
            {
                if (!hasRemain)
                {
                    remain = groupRemain;
                    hasRemain = true;
                }

                if (!hasExplicitTotal && groupTotal > 0)
                {
                    total = groupTotal;
                    hasExplicitTotal = true;
                }

                if (!hasUsed && groupUsed > 0)
                {
                    used = groupUsed;
                    hasUsed = true;
                }
            }

            if (!hasRemain && !hasExplicitTotal)
            {
                return new QuotaSnapshot(
                    ProviderKind.WorkBuddy,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                    ProviderState.Error,
                    SourceNote: sourceNote,
                    StatusMessage: "未在返回数据中解析到积分字段");
            }

            if (!hasRemain && hasExplicitTotal && hasUsed)
            {
                remain = Math.Max(0, total - used);
            }
            else if (!hasUsed && hasExplicitTotal && hasRemain)
            {
                used = Math.Max(0, total - remain);
            }

            var planName = GetString(data, ["SubscriptionPackageName", "subscriptionPackageName", "planName", "PlanName", "planCode", "PlanCode"]);
            if (string.IsNullOrWhiteSpace(planName))
            {
                var isPaid = TryGetBool(data, ["isPaidUser", "IsPaidUser"], out var paid) && paid;
                planName = isPaid ? "Pro" : "Free";
            }

            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Ok,
                PlanBadge: planName,
                SourceNote: sourceNote,
                Credits: new CreditsInfo(remain, total, used, planName, breakdown),
                UpdatedAt: now);
        }
        catch (JsonException ex)
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Error,
                SourceNote: sourceNote,
                StatusMessage: $"WorkBuddy JSON 解析失败: {ex.Message}");
        }
    }

    private static bool TryGetPropertyExact(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var val = prop.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static bool TryGetInt(JsonElement element, string[] names, out int value)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryGetBool(JsonElement element, string[] names, out bool value)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && (prop.ValueKind is JsonValueKind.True or JsonValueKind.False))
            {
                value = prop.GetBoolean();
                return true;
            }
        }

        value = false;
        return false;
    }

    private static bool TryGetDouble(JsonElement element, string[] names, out double value)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && TryParseDoubleElement(prop, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryParseDoubleElement(JsonElement prop, out double value)
    {
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
        {
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}

public static class BrowserUserAgentDetector
{
    private static readonly Lazy<IReadOnlyList<string>> CachedUserAgents = new(DetectInstalledBrowserUserAgents);

    public static IReadOnlyList<string> GetInstalledBrowserUserAgents() => CachedUserAgents.Value;

    private static IReadOnlyList<string> DetectInstalledBrowserUserAgents()
    {
        var list = new List<string>();

        var edgeMajor = ReadMajorVersion(Registry.CurrentUser, @"Software\Microsoft\Edge\BLBeacon", "version")
                        ?? ReadMajorVersion(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}", "pv");
        if (!string.IsNullOrEmpty(edgeMajor))
        {
            list.Add($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{edgeMajor}.0.0.0 Safari/537.36 Edg/{edgeMajor}.0.0.0");
        }

        var chromeMajor = ReadMajorVersion(Registry.CurrentUser, @"Software\Google\Chrome\BLBeacon", "version")
                          ?? ReadMajorVersion(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Google\Update\Clients\{8A69D345-D564-463c-AFF1-A69D9E530F96}", "pv");
        if (!string.IsNullOrEmpty(chromeMajor))
        {
            list.Add($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{chromeMajor}.0.0.0 Safari/537.36");
        }

        if (list.Count == 0)
        {
            list.Add("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36");
        }

        return list;
    }

    private static string? ReadMajorVersion(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey, writable: false);
            var ver = key?.GetValue(valueName) as string;
            if (string.IsNullOrWhiteSpace(ver))
            {
                return null;
            }

            var major = ver.Split('.')[0].Trim();
            return int.TryParse(major, out _) ? major : null;
        }
        catch
        {
            return null;
        }
    }
}

public sealed partial class WorkBuddyQuotaProvider(
    HttpClient httpClient,
    Func<WorkBuddyProviderConfig> configResolver,
    Func<IReadOnlyList<string>>? userAgentCandidatesResolver = null) : IQuotaProvider
{
    public const string OfficialChinaEndpoint = "https://www.workbuddy.cn/billing/meter/get-user-resource-summary";
    public const string OfficialPlansPageUrl = "https://www.workbuddy.cn/profile/plans-usage";

    private readonly Func<IReadOnlyList<string>> _uaResolver =
        userAgentCandidatesResolver ?? BrowserUserAgentDetector.GetInstalledBrowserUserAgents;
    private string? _cachedWorkingUserAgent;

    public ProviderKind Kind => ProviderKind.WorkBuddy;

    public async Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var cfg = configResolver();
        return cfg.Mode == WorkBuddyAuthMode.LocalGateway
            ? await FetchFromLocalGatewayAsync(cfg, cancellationToken)
            : await FetchFromOfficialChinaAsync(cfg, cancellationToken);
    }

    private async Task<QuotaSnapshot> FetchFromOfficialChinaAsync(WorkBuddyProviderConfig cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.AuthTokenOrCookie))
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Unconfigured,
                PlanBadge: "CN",
                SourceNote: "workbuddy.cn",
                StatusMessage: "请在设置中填入 workbuddy.cn Token/Cookie 或配置本地网关");
        }

        var parsedInput = ParseAuthInput(cfg.AuthTokenOrCookie, cfg.AccountUid);
        var uaCandidates = BuildUserAgentOrder(parsedInput.UserAgent);

        try
        {
            HttpStatusCode lastStatus = HttpStatusCode.Unauthorized;
            string lastBody = "";

            foreach (var ua in uaCandidates)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, OfficialChinaEndpoint)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("Origin", "https://www.workbuddy.cn");
                req.Headers.TryAddWithoutValidation("Referer", OfficialPlansPageUrl);

                if (!string.IsNullOrWhiteSpace(ua))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", ua);
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.Cookie))
                {
                    req.Headers.TryAddWithoutValidation("Cookie", parsedInput.Cookie);
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.BearerToken))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", parsedInput.BearerToken);
                }

                if (!string.IsNullOrWhiteSpace(parsedInput.AccountUid))
                {
                    req.Headers.TryAddWithoutValidation("X-Account-Uid", parsedInput.AccountUid);
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

                using var resp = await httpClient.SendAsync(req, timeoutCts.Token);
                lastStatus = resp.StatusCode;
                lastBody = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

                if (resp.IsSuccessStatusCode)
                {
                    _cachedWorkingUserAgent = ua;
                    return WorkBuddyQuotaParser.ParseResourceSummaryJson(lastBody, DateTimeOffset.UtcNow, "workbuddy.cn");
                }

                // Only retry alternate browser UAs when WorkBuddy rejects session UA mismatch (HTTP 401).
                if (resp.StatusCode != HttpStatusCode.Unauthorized)
                {
                    break;
                }
            }

            if (lastStatus is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new QuotaSnapshot(
                    ProviderKind.WorkBuddy,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                    ProviderState.Error,
                    PlanBadge: "CN",
                    SourceNote: "workbuddy.cn",
                    StatusMessage: $"授权已失效 (HTTP {(int)lastStatus})，请更新 Cookie 或直接粘贴「复制为 cURL」");
            }

            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Error,
                PlanBadge: "CN",
                SourceNote: "workbuddy.cn",
                StatusMessage: $"接口请求失败 (HTTP {(int)lastStatus})");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Error,
                PlanBadge: "CN",
                SourceNote: "workbuddy.cn",
                StatusMessage: "WorkBuddy 请求超时");
        }
        catch (Exception ex)
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Error,
                PlanBadge: "CN",
                SourceNote: "workbuddy.cn",
                StatusMessage: $"网络错误: {ex.Message}");
        }
    }

    private IReadOnlyList<string> BuildUserAgentOrder(string? explicitUa)
    {
        var order = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitUa))
        {
            order.Add(explicitUa);
        }

        if (!string.IsNullOrWhiteSpace(_cachedWorkingUserAgent))
        {
            order.Add(_cachedWorkingUserAgent);
        }

        foreach (var ua in _uaResolver())
        {
            if (!string.IsNullOrWhiteSpace(ua))
            {
                order.Add(ua);
            }
        }

        return order.Distinct(StringComparer.Ordinal).ToList();
    }

    private sealed record ParsedAuthInput(string? Cookie, string? BearerToken, string? UserAgent, string? AccountUid);

    private static ParsedAuthInput ParseAuthInput(string rawInput, string? configuredUid)
    {
        var raw = rawInput.Trim();
        var uid = string.IsNullOrWhiteSpace(configuredUid) ? null : configuredUid.Trim();

        // Support pasting full "Copy as cURL" directly from Edge/Chrome DevTools.
        if (raw.StartsWith("curl ", StringComparison.OrdinalIgnoreCase))
        {
            var cookie = ExtractCurlHeader(raw, "cookie") ?? ExtractCurlCookieFlag(raw);
            var auth = ExtractCurlHeader(raw, "authorization");
            var ua = ExtractCurlHeader(raw, "user-agent");
            var curlUid = ExtractCurlHeader(raw, "x-account-uid");

            string? bearer = null;
            if (!string.IsNullOrWhiteSpace(auth))
            {
                bearer = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? auth["Bearer ".Length..].Trim()
                    : auth.Trim();
            }

            return new ParsedAuthInput(cookie, bearer, ua, uid ?? curlUid);
        }

        if (LooksLikeCookie(raw))
        {
            var cookieValue = raw.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)
                ? raw["Cookie:".Length..].Trim()
                : raw;
            return new ParsedAuthInput(cookieValue, null, null, uid);
        }

        var token = raw.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? raw["Bearer ".Length..].Trim()
            : raw;
        return new ParsedAuthInput(null, token, null, uid);
    }

    private static string? ExtractCurlHeader(string curl, string headerName)
    {
        var pattern = $@"(?:-H|--header)\s+['""]{Regex.Escape(headerName)}\s*:\s*([^'""]+)['""]";
        var m = Regex.Match(curl, pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"(?:-b|--cookie)\s+['""]([^'""]+)['""]", RegexOptions.IgnoreCase)]
    private static partial Regex CurlCookieRegex();

    private static string? ExtractCurlCookieFlag(string curl)
    {
        var m = CurlCookieRegex().Match(curl);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private async Task<QuotaSnapshot> FetchFromLocalGatewayAsync(WorkBuddyProviderConfig cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.GatewayUrl) || !Uri.TryCreate(cfg.GatewayUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Unconfigured,
                PlanBadge: "CN",
                SourceNote: "本地网关",
                StatusMessage: "请在设置中填写有效的本地网关地址（如 http://127.0.0.1:8000/v1/balance）");
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrWhiteSpace(cfg.GatewayKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.GatewayKey.Trim());
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            using var resp = await httpClient.SendAsync(req, timeoutCts.Token);
            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (!resp.IsSuccessStatusCode)
            {
                return new QuotaSnapshot(
                    ProviderKind.WorkBuddy,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                    ProviderState.Error,
                    SourceNote: "本地网关",
                    StatusMessage: $"本地网关返回异常 (HTTP {(int)resp.StatusCode})");
            }

            return WorkBuddyQuotaParser.ParseResourceSummaryJson(body, DateTimeOffset.UtcNow, "本地网关");
        }
        catch (Exception ex)
        {
            return new QuotaSnapshot(
                ProviderKind.WorkBuddy,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.WorkBuddy),
                ProviderState.Error,
                SourceNote: "本地网关",
                StatusMessage: $"无法连接本地网关: {ex.Message}");
        }
    }

    private static bool LooksLikeCookie(string raw)
    {
        if (raw.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (raw.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return raw.Contains('=') && (raw.Contains(';') || !raw.Contains('.'));
    }
}
