using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaHUD.Models;

namespace QuotaHUD.Services.Providers;

public static class AntigravityQuotaParser
{
    public static QuotaSnapshot ParseUsageJson(string json, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Error,
                SourceNote: "agy CLI",
                StatusMessage: "agy usage 返回内容为空");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var payloadRoot = UnwrapCommandData(root);
            var planBadge = ExtractPlanBadge(root) ?? ExtractPlanBadge(payloadRoot);
            var windows = new List<QuotaWindow>();

            if (payloadRoot.ValueKind == JsonValueKind.Array)
            {
                CollectArrayBuckets(payloadRoot, null, windows);
            }
            else if (payloadRoot.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(payloadRoot, "groups", out var groupsProp) && groupsProp.ValueKind == JsonValueKind.Array)
                {
                    CollectGroupedBuckets(groupsProp, windows);
                }

                foreach (var arrayProp in new[] { "buckets", "quotas", "pools", "models", "usage", "limits" })
                {
                    if (TryGetPropertyIgnoreCase(payloadRoot, arrayProp, out var prop))
                    {
                        if (prop.ValueKind == JsonValueKind.Array)
                        {
                            CollectArrayBuckets(prop, null, windows);
                        }
                        else if (prop.ValueKind == JsonValueKind.Object)
                        {
                            CollectKeyedBuckets(prop, windows);
                        }
                    }
                }

                if (windows.Count == 0 && TryExtractWindowFromObject(payloadRoot, null, null, out var direct))
                {
                    windows.Add(direct);
                }
            }

            if (windows.Count == 0)
            {
                return new QuotaSnapshot(
                    ProviderKind.Antigravity,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                    ProviderState.Error,
                    PlanBadge: planBadge,
                    SourceNote: "agy CLI",
                    StatusMessage: "未解析到可用额度分桶（可能为 API Key 或企业按量账户）");
            }

            var ordered = windows
                .OrderBy(w => w.Group?.Equals("Gemini", StringComparison.OrdinalIgnoreCase) == true ? 0 : 1)
                .ThenBy(w => w.Label.Contains("5H", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();

            var creditsHint = ExtractAiCreditsNote(root) ?? ExtractAiCreditsNote(payloadRoot);

            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Ok,
                PlanBadge: planBadge,
                SourceNote: "agy CLI",
                StatusMessage: creditsHint,
                Windows: ordered,
                UpdatedAt: now);
        }
        catch (JsonException ex)
        {
            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Error,
                SourceNote: "agy CLI",
                StatusMessage: $"agy JSON 解析失败: {ex.Message}");
        }
    }

    private static JsonElement UnwrapCommandData(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(root, "command", out var cmd) &&
                cmd.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(cmd, "data", out var cmdData) &&
                cmdData.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return cmdData;
            }

            if (TryGetPropertyIgnoreCase(root, "data", out var data) &&
                data.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return data;
            }
        }

        return root;
    }

    private static void CollectGroupedBuckets(JsonElement groupsArray, List<QuotaWindow> windows)
    {
        foreach (var groupObj in groupsArray.EnumerateArray())
        {
            if (groupObj.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var groupName = GetString(groupObj, ["name", "group", "id", "title"]);
            if (TryGetPropertyIgnoreCase(groupObj, "buckets", out var buckets) && buckets.ValueKind == JsonValueKind.Array)
            {
                CollectArrayBuckets(buckets, groupName, windows);
            }
        }
    }

    private static void CollectArrayBuckets(JsonElement array, string? parentGroup, List<QuotaWindow> windows)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGetBool(item, "disabled", out var disabled) && disabled)
            {
                continue;
            }

            if (TryExtractWindowFromObject(item, null, parentGroup, out var window))
            {
                windows.Add(window);
            }
        }
    }

    private static void CollectKeyedBuckets(JsonElement obj, List<QuotaWindow> windows)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGetBool(prop.Value, "disabled", out var disabled) && disabled)
            {
                continue;
            }

            if (TryExtractWindowFromObject(prop.Value, prop.Name, null, out var window))
            {
                windows.Add(window);
            }
        }
    }

    private static bool TryExtractWindowFromObject(JsonElement obj, string? fallbackKey, string? parentGroup, out QuotaWindow window)
    {
        window = null!;

        double? remainingPercent = null;
        if (TryGetDouble(obj, ["remaining_fraction", "remainingFraction", "fraction"], out var fraction))
        {
            remainingPercent = fraction <= 1.0001 ? fraction * 100.0 : fraction;
        }
        else if (TryGetDouble(obj, ["remaining_percent", "remainingPercent"], out var remPct))
        {
            remainingPercent = remPct;
        }
        else if (TryGetDouble(obj, ["used_percent", "usedPercent"], out var usedPct))
        {
            remainingPercent = 100.0 - usedPct;
        }
        else if (TryGetDouble(obj, ["used_fraction", "usedFraction"], out var usedFrac))
        {
            remainingPercent = 100.0 - (usedFrac <= 1.0001 ? usedFrac * 100.0 : usedFrac);
        }

        if (remainingPercent is null)
        {
            return false;
        }

        var itemId = GetString(obj, ["id"]);
        var groupRaw = GetString(obj, ["group", "family", "model_group", "modelGroup", "pool", "provider"]) ?? parentGroup ?? itemId ?? fallbackKey ?? "";
        var windowRaw = GetString(obj, ["window", "window_type", "windowType", "period", "duration", "name", "id"]) ?? fallbackKey ?? "";

        var group = NormalizeGroup(groupRaw, itemId ?? fallbackKey);
        var period = NormalizeWindowPeriod(windowRaw, itemId ?? fallbackKey);
        var label = string.IsNullOrEmpty(group) ? period : $"{group} {period}";
        var resetsAt = GetDateTimeOffset(obj, ["reset_time", "resetTime", "resets_at", "resetsAt"]);

        window = new QuotaWindow(label.Trim(), Math.Clamp(remainingPercent.Value, 0.0, 100.0), resetsAt, group);
        return true;
    }

    private static string NormalizeGroup(string raw, string? fallbackKey)
    {
        var combined = $"{raw} {fallbackKey}".ToLowerInvariant();
        if (combined.Contains("gemini") ||
            combined.Contains("neon") ||
            combined.Contains("carbon") ||
            combined.Contains("hydrogen") ||
            combined.Contains("starter") ||
            combined.Contains("baseline") ||
            combined.Contains("default") ||
            combined.Contains("antigravity") ||
            combined.Contains("google"))
        {
            return "Gemini";
        }

        if (combined.Contains("3p") || combined.Contains("claude") || combined.Contains("anthropic") || combined.Contains("third"))
        {
            return "3P";
        }

        if (combined.Contains("gpt") || combined.Contains("openai"))
        {
            return "GPT";
        }

        return string.IsNullOrWhiteSpace(raw) ? "Gemini" : raw.Trim();
    }

    private static string NormalizeWindowPeriod(string raw, string? fallbackKey)
    {
        var combined = $"{raw} {fallbackKey}".ToLowerInvariant();
        if (combined.Contains("5h") || combined.Contains("5_h") || combined.Contains("5-h") || combined.Contains("300"))
        {
            return "5H";
        }

        if (combined.Contains("week") || combined.Contains("7d") || combined.Contains("7_d") || combined.Contains("10080"))
        {
            return "7D";
        }

        if (combined.Contains("day") || combined.Contains("24h") || combined.Contains("1d"))
        {
            return "24H";
        }

        return string.IsNullOrWhiteSpace(raw) ? "额度" : raw.ToUpperInvariant();
    }

    private static string? ExtractPlanBadge(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string[] keys = ["plan", "tier", "plan_name", "planName", "subscription", "plan_tier", "planTier"];
        var raw = GetString(root, keys);

        if (string.IsNullOrWhiteSpace(raw))
        {
            foreach (var nestedKey in new[] { "account", "user", "subscription", "plan_info", "planInfo" })
            {
                if (TryGetPropertyIgnoreCase(root, nestedKey, out var nested) && nested.ValueKind == JsonValueKind.Object)
                {
                    raw = GetString(nested, keys);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var lower = raw.ToLowerInvariant();
        if (lower.Contains("ultra"))
        {
            if (lower.Contains("20x")) return "Ultra 20x";
            if (lower.Contains("5x")) return "Ultra 5x";
            return "Ultra";
        }

        if (lower.Contains("pro"))
        {
            return lower.Contains("trial") ? "Pro Trial" : "Pro";
        }

        if (lower.Contains("plus")) return "Plus";
        if (lower.Contains("team")) return lower.Contains("premium") ? "Team+" : "Team";
        if (lower.Contains("enterprise")) return "Ent";
        if (lower.Contains("starter") || lower.Contains("free")) return "Free";
        return raw.Length > 12 ? raw[..12] : raw;
    }

    private static string? ExtractAiCreditsNote(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TryGetDouble(root, ["ai_credits_remaining", "aiCreditsRemaining", "credits_remaining", "creditsRemaining"], out var direct) && direct > 0)
        {
            return $"AI Credits 余额: {direct:N0}";
        }

        foreach (var nestedKey in new[] { "ai_credits", "aiCredits", "credits" })
        {
            if (TryGetPropertyIgnoreCase(root, nestedKey, out var nested) &&
                nested.ValueKind == JsonValueKind.Object &&
                TryGetDouble(nested, ["remaining", "balance", "available"], out var remain) &&
                remain > 0)
            {
                return $"AI Credits 余额: {remain:N0}";
            }
        }

        return null;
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

    private static bool TryGetBool(JsonElement element, string name, out bool result)
    {
        if (TryGetPropertyIgnoreCase(element, name, out var prop) && (prop.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            result = prop.GetBoolean();
            return true;
        }

        result = false;
        return false;
    }

    private static bool TryGetDouble(JsonElement element, string[] names, out double result)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out result))
                {
                    return true;
                }

                if (prop.ValueKind == JsonValueKind.String &&
                    double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                {
                    return true;
                }
            }
        }

        result = 0;
        return false;
    }

    private static string? GetString(JsonElement element, string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }

        return null;
    }

    private static DateTimeOffset? GetDateTimeOffset(JsonElement element, string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetPropertyIgnoreCase(element, name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(prop.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return parsed;
            }

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var unix))
            {
                return unix > 1_000_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                    : DateTimeOffset.FromUnixTimeSeconds(unix);
            }
        }

        return null;
    }
}

public sealed class AntigravityQuotaProvider(Func<string?> cliPathResolver) : IQuotaProvider
{
    private string? _cachedAgyPath;
    private string? _lastConfiguredPath;

    public ProviderKind Kind => ProviderKind.Antigravity;

    public async Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var exe = GetCachedAgyPath();
        if (exe is null)
        {
            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Unconfigured,
                SourceNote: "agy CLI",
                StatusMessage: "未检测到 agy CLI（在设置中可一键查看安装命令或指定路径）");
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "usage --json",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return new QuotaSnapshot(
                    ProviderKind.Antigravity,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                    ProviderState.Error,
                    SourceNote: "agy CLI",
                    StatusMessage: "无法启动 agy 进程");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                var combinedErr = stderr.ToLowerInvariant();
                var friendly = combinedErr.Contains("login") || combinedErr.Contains("auth") || combinedErr.Contains("sign in")
                    ? "agy 未登录，请先在终端运行 agy 登录 Google 账号"
                    : $"agy 返回异常 ({process.ExitCode}): {Truncate(stderr, 80)}";

                return new QuotaSnapshot(
                    ProviderKind.Antigravity,
                    QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                    ProviderState.Error,
                    SourceNote: "agy CLI",
                    StatusMessage: friendly);
            }

            return AntigravityQuotaParser.ParseUsageJson(stdout, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Error,
                SourceNote: "agy CLI",
                StatusMessage: "agy usage 请求超时");
        }
        catch (Exception ex)
        {
            return new QuotaSnapshot(
                ProviderKind.Antigravity,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Antigravity),
                ProviderState.Error,
                SourceNote: "agy CLI",
                StatusMessage: $"读取失败: {Truncate(ex.Message, 80)}");
        }
    }

    private string? GetCachedAgyPath()
    {
        var configured = cliPathResolver();
        if (string.Equals(configured, _lastConfiguredPath, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_cachedAgyPath) &&
            File.Exists(_cachedAgyPath))
        {
            return _cachedAgyPath;
        }

        _lastConfiguredPath = configured;
        _cachedAgyPath = ResolveAgyPath(configured);
        return _cachedAgyPath;
    }

    public static string? ResolveAgyPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            return configuredPath;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Path.Combine(localAppData, "agy", "bin", "agy.exe"),
            Path.Combine(userProfile, ".local", "bin", "agy.exe"),
            Path.Combine(userProfile, ".antigravity", "bin", "agy.exe"),
            Path.Combine(userProfile, ".gemini", "antigravity", "bin", "agy.exe"),
            Path.Combine(localAppData, "Programs", "antigravity-cli", "agy.exe"),
            Path.Combine(localAppData, "Programs", "agy", "agy.exe")
        };

        var directMatch = candidates.FirstOrDefault(File.Exists);
        if (directMatch is not null)
        {
            return directMatch;
        }

        var combinedPath = string.Join(";",
            Environment.GetEnvironmentVariable("PATH") ?? "",
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "",
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "");

        foreach (var dir in combinedPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var name in new[] { "agy.exe", "agy.cmd", "agy.bat" })
            {
                var candidate = Path.Combine(dir.Trim(), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? "" : (text.Length <= max ? text : text[..max] + "...");
}
