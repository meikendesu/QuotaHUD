using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaHUD.Models;

namespace QuotaHUD.Services.Providers;

public static class CodexQuotaParser
{
    public static QuotaSnapshot ParseLatestFromSessionsDirectory(string? sessionsDirectory, DateTimeOffset now)
    {
        var dir = string.IsNullOrWhiteSpace(sessionsDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions")
            : sessionsDirectory;

        if (!Directory.Exists(dir))
        {
            return new QuotaSnapshot(
                ProviderKind.Codex,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Codex),
                ProviderState.Unconfigured,
                SourceNote: "本地日志",
                StatusMessage: "未找到 Codex 会话目录（~/.codex/sessions）");
        }

        try
        {
            var files = new DirectoryInfo(dir)
                .EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(8);

            foreach (var file in files)
            {
                var snapshot = ParseLatestFromJsonlFile(file.FullName, file.LastWriteTimeUtc);
                if (snapshot is not null)
                {
                    return snapshot;
                }
            }

            return new QuotaSnapshot(
                ProviderKind.Codex,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Codex),
                ProviderState.Unconfigured,
                SourceNote: "本地日志",
                StatusMessage: "尚未在 Codex 日志中发现额度快照");
        }
        catch (Exception ex)
        {
            return new QuotaSnapshot(
                ProviderKind.Codex,
                QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Codex),
                ProviderState.Error,
                SourceNote: "本地日志",
                StatusMessage: $"读取 Codex 日志失败: {ex.Message}");
        }
    }

    public static QuotaSnapshot? ParseLatestFromJsonlFile(
        string filePath,
        DateTimeOffset fileTimestamp,
        int maxBytesToScan = 2 * 1024 * 1024)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length == 0)
        {
            return null;
        }

        // Read backwards in expanding tail chunks (64 KB -> 256 KB -> 1 MB -> maxBytesToScan)
        // so even a 1 GB+ rollout log finishes in <1 ms with ~64 KB allocation.
        var maxScan = Math.Min(fs.Length, Math.Max(64 * 1024, (long)maxBytesToScan));
        long scannedBytes = 0;
        var chunkBytes = 64 * 1024;
        QuotaSnapshot? fallbackCandidate = null;

        while (scannedBytes < maxScan)
        {
            var toRead = (int)Math.Min(chunkBytes, maxScan - scannedBytes);
            var readStart = fs.Length - scannedBytes - toRead;
            fs.Seek(readStart, SeekOrigin.Begin);

            var buffer = new byte[toRead];
            var totalRead = 0;
            while (totalRead < toRead)
            {
                var n = fs.Read(buffer, totalRead, toRead - totalRead);
                if (n <= 0)
                {
                    break;
                }

                totalRead += n;
            }

            if (totalRead == 0)
            {
                break;
            }

            // Skip partial first line when not at start of file.
            var startOffset = 0;
            if (readStart > 0)
            {
                var firstNewline = Array.IndexOf(buffer, (byte)'\n', 0, totalRead);
                if (firstNewline >= 0 && firstNewline + 1 < totalRead)
                {
                    startOffset = firstNewline + 1;
                }
            }

            var text = Encoding.UTF8.GetString(buffer, startOffset, totalRead - startOffset);
            var lines = text.Split('\n');

            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i].TrimEnd('\r');
                if (!line.Contains("\"rate_limits\"", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (!doc.RootElement.TryGetProperty("payload", out var payload) ||
                        !payload.TryGetProperty("rate_limits", out var rateLimits) ||
                        rateLimits.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var parsed = ParseRateLimitsElement(rateLimits, "本地日志", fileTimestamp);
                    if (parsed is null)
                    {
                        continue;
                    }

                    var limitId = GetString(rateLimits, ["limit_id", "limitId"]);
                    if (string.Equals(limitId, "codex", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(limitId))
                    {
                        return parsed;
                    }

                    fallbackCandidate ??= parsed;
                }
                catch (JsonException)
                {
                    // Ignore truncated line still being appended by Codex.
                }
            }

            scannedBytes += totalRead;
            chunkBytes = Math.Min(chunkBytes * 4, 1024 * 1024);
        }

        return fallbackCandidate;
    }

    public static QuotaSnapshot? ParseAppServerRpcResponse(string rpcJsonLine, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(rpcJsonLine))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(rpcJsonLine);
            var root = doc.RootElement;
            if (!TryGetPropertyIgnoreCase(root, "result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (TryGetPropertyIgnoreCase(result, "rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(byId, "codex", out var codexEntry))
                {
                    var parsed = ParseRateLimitsElement(codexEntry, "实时 RPC", now);
                    if (parsed is not null)
                    {
                        return parsed;
                    }
                }
            }

            if (TryGetPropertyIgnoreCase(result, "rateLimits", out var rl) ||
                TryGetPropertyIgnoreCase(result, "rate_limits", out rl))
            {
                return ParseRateLimitsElement(rl, "实时 RPC", now);
            }

            return ParseRateLimitsElement(result, "实时 RPC", now);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static QuotaSnapshot? ParseRateLimitsElement(JsonElement rateLimits, string sourceNote, DateTimeOffset timestamp)
    {
        if (rateLimits.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var windows = new List<QuotaWindow>();

        if (TryGetPropertyIgnoreCase(rateLimits, "primary", out var primary) && primary.ValueKind == JsonValueKind.Object)
        {
            if (TryParseWindow(primary, defaultLabel: "5H", out var primaryWin))
            {
                windows.Add(primaryWin);
            }
        }

        if (TryGetPropertyIgnoreCase(rateLimits, "secondary", out var secondary) && secondary.ValueKind == JsonValueKind.Object)
        {
            if (TryParseWindow(secondary, defaultLabel: "7D", out var secondaryWin))
            {
                windows.Add(secondaryWin);
            }
        }

        if (windows.Count == 0)
        {
            return null;
        }

        var planRaw = GetString(rateLimits, ["plan_type", "planType"]);
        var planBadge = FormatPlanBadge(planRaw);

        return new QuotaSnapshot(
            ProviderKind.Codex,
            QuotaSnapshot.GetDefaultDisplayName(ProviderKind.Codex),
            ProviderState.Ok,
            PlanBadge: planBadge,
            SourceNote: sourceNote,
            Windows: windows,
            UpdatedAt: timestamp);
    }

    private static bool TryParseWindow(JsonElement elem, string defaultLabel, out QuotaWindow window)
    {
        window = null!;
        if (!TryGetDouble(elem, ["used_percent", "usedPercent"], out var usedPercent))
        {
            return false;
        }

        var windowMins = TryGetInt(elem, ["window_minutes", "windowDurationMins", "windowMinutes"], out var mins)
            ? mins
            : (int?)null;

        var label = windowMins switch
        {
            >= 240 and <= 360 => "5H",
            >= 9000 and <= 11000 => "7D",
            >= 1380 and <= 1500 => "24H",
            > 0 => $"{windowMins.Value / 60}H",
            _ => defaultLabel
        };

        DateTimeOffset? resetsAt = null;
        if (TryGetLong(elem, ["resets_at", "resetsAt"], out var unix) && unix > 0)
        {
            resetsAt = unix > 1_000_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                : DateTimeOffset.FromUnixTimeSeconds(unix);
        }

        var remaining = Math.Clamp(100.0 - usedPercent, 0.0, 100.0);
        window = new QuotaWindow(label, remaining, resetsAt, "Codex");
        return true;
    }

    private static string? FormatPlanBadge(string? planRaw)
    {
        if (string.IsNullOrWhiteSpace(planRaw))
        {
            return null;
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(planRaw.Trim().ToLowerInvariant());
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
                return prop.GetString();
            }
        }

        return null;
    }

    private static bool TryGetDouble(JsonElement element, string[] names, out double value)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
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

    private static bool TryGetLong(JsonElement element, string[] names, out long value)
    {
        foreach (var name in names)
        {
            if (TryGetPropertyIgnoreCase(element, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }
}

public sealed class CodexQuotaProvider : IQuotaProvider, IDisposable
{
    private readonly Func<string?> _cliPathResolver;
    private readonly Func<string?> _sessionsPathResolver;
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounceTimer;
    private string? _cachedCliPath;
    private string? _lastConfiguredCliPath;
    private DateTimeOffset _lastRpcUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _nextWindowResetUtc;
    private volatile bool _forceRpcNext = true;

    public event Action? LocalSessionChanged;

    public ProviderKind Kind => ProviderKind.Codex;

    public CodexQuotaProvider(Func<string?> cliPathResolver, Func<string?> sessionsPathResolver)
    {
        _cliPathResolver = cliPathResolver;
        _sessionsPathResolver = sessionsPathResolver;
        StartWatchingSessions();
    }

    public void RequestLiveRpcOnNextFetch() => _forceRpcNext = true;

    public QuotaSnapshot ReadLocalSnapshotFast() =>
        CodexQuotaParser.ParseLatestFromSessionsDirectory(_sessionsPathResolver(), DateTimeOffset.UtcNow);

    public async Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var resetPassed = _nextWindowResetUtc.HasValue && now >= _nextWindowResetUtc.Value;
        var rpcDue = _forceRpcNext || resetPassed || (now - _lastRpcUtc) >= TimeSpan.FromMinutes(3);

        if (rpcDue)
        {
            _forceRpcNext = false;
            _lastRpcUtc = now;
            var live = await TryFetchFromAppServerAsync(cancellationToken);
            if (live is not null)
            {
                TrackNextReset(live);
                return live;
            }
        }

        var local = CodexQuotaParser.ParseLatestFromSessionsDirectory(_sessionsPathResolver(), now);
        TrackNextReset(local);
        return local;
    }

    private void TrackNextReset(QuotaSnapshot snapshot)
    {
        var earliest = snapshot.Windows
            .Where(w => w.ResetsAt.HasValue && w.ResetsAt.Value > DateTimeOffset.UtcNow)
            .Select(w => w.ResetsAt!.Value)
            .DefaultIfEmpty()
            .Min();
        _nextWindowResetUtc = earliest == default ? null : earliest;
    }

    private string? GetCachedCodexCliPath()
    {
        var configured = _cliPathResolver();
        if (string.Equals(configured, _lastConfiguredCliPath, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_cachedCliPath) &&
            File.Exists(_cachedCliPath))
        {
            return _cachedCliPath;
        }

        _lastConfiguredCliPath = configured;
        _cachedCliPath = ResolveCodexCliPath(configured);
        return _cachedCliPath;
    }

    public static string? ResolveCodexCliPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            return configuredPath;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Path.Combine(userProfile, ".codex", "plugins", ".plugin-appserver", "codex.exe"),
            Path.Combine(userProfile, ".codex", ".sandbox-bin", "codex.exe")
        };

        var preferred = candidates.FirstOrDefault(File.Exists);
        if (preferred is not null)
        {
            return preferred;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in new[] { "codex.exe", "codex.cmd" })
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

    private async Task<QuotaSnapshot?> TryFetchFromAppServerAsync(CancellationToken cancellationToken)
    {
        var exe = GetCachedCodexCliPath();
        if (exe is null)
        {
            return null;
        }

        Process? process = null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "app-server",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8
            };

            process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            // Codex app-server expects LF-delimited UTF-8 JSON without BOM.
            process.StandardInput.NewLine = "\n";
            _ = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.StandardInput.WriteLineAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"QuotaHUD","version":"1.0.0"}}}""");
            await process.StandardInput.FlushAsync(timeoutCts.Token);

            var initOk = await WaitForResponseIdAsync(process.StandardOutput, expectedId: 1, timeoutCts.Token);
            if (initOk is null)
            {
                return null;
            }

            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"initialized"}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"account/rateLimits/read","params":{}}""");
            await process.StandardInput.FlushAsync(timeoutCts.Token);

            var rateLimitsLine = await WaitForResponseIdAsync(process.StandardOutput, expectedId: 2, timeoutCts.Token);
            if (rateLimitsLine is null)
            {
                return null;
            }

            return CodexQuotaParser.ParseAppServerRpcResponse(rateLimitsLine, DateTimeOffset.UtcNow);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best-effort cleanup.
                }

                process.Dispose();
            }
        }
    }

    private static async Task<string?> WaitForResponseIdAsync(StreamReader reader, int expectedId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                return null;
            }

            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("id", out var idProp) &&
                    idProp.ValueKind == JsonValueKind.Number &&
                    idProp.TryGetInt32(out var id) &&
                    id == expectedId)
                {
                    return line;
                }
            }
            catch (JsonException)
            {
                // Skip non-JSON log lines.
            }
        }

        return null;
    }

    private void StartWatchingSessions()
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(_sessionsPathResolver())
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions")
                : _sessionsPathResolver()!;

            if (!Directory.Exists(dir))
            {
                return;
            }

            _debounceTimer = new System.Threading.Timer(_ => LocalSessionChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(dir, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            FileSystemEventHandler handler = (_, _) => _debounceTimer?.Change(600, Timeout.Infinite);
            _watcher.Changed += handler;
            _watcher.Created += handler;
        }
        catch
        {
            // Non-fatal if directory cannot be watched.
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounceTimer?.Dispose();
    }
}
