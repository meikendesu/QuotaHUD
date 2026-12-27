using System.Collections.Concurrent;
using QuotaHUD.Models;
using QuotaHUD.Services.Providers;

namespace QuotaHUD.Services;

public sealed class QuotaCoordinator
{
    private readonly Dictionary<ProviderKind, IQuotaProvider> _providers;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<ProviderKind, QuotaSnapshot> _snapshots = new();
    private readonly ConcurrentDictionary<ProviderKind, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<ProviderKind, DateTimeOffset> _lastAttemptAt = new();
    private readonly ConcurrentDictionary<ProviderKind, int> _consecutiveErrors = new();

    public event Action<QuotaSnapshot>? SnapshotUpdated;

    public QuotaCoordinator(IEnumerable<IQuotaProvider> providers, Func<DateTimeOffset>? clock = null)
    {
        _providers = providers.ToDictionary(p => p.Kind);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            _snapshots[kind] = QuotaSnapshot.CreateLoading(kind);
            _locks[kind] = new SemaphoreSlim(1, 1);
            _consecutiveErrors[kind] = 0;
        }
    }

    public QuotaSnapshot GetSnapshot(ProviderKind kind) =>
        _snapshots.TryGetValue(kind, out var snapshot) ? snapshot : QuotaSnapshot.CreateLoading(kind);

    public IReadOnlyDictionary<ProviderKind, QuotaSnapshot> GetAllSnapshots() =>
        new Dictionary<ProviderKind, QuotaSnapshot>(_snapshots);

    public void PublishSnapshot(QuotaSnapshot snapshot)
    {
        _snapshots[snapshot.Provider] = snapshot;
        SnapshotUpdated?.Invoke(snapshot);
    }

    public async Task RefreshAllAsync(bool force, CancellationToken cancellationToken)
    {
        var tasks = _providers.Keys.Select(kind => RefreshProviderAsync(kind, force, cancellationToken));
        await Task.WhenAll(tasks);
    }

    public async Task RefreshDueAsync(IReadOnlyDictionary<ProviderKind, TimeSpan> intervals, CancellationToken cancellationToken)
    {
        var now = _clock();
        var tasks = new List<Task>();

        foreach (var kind in _providers.Keys)
        {
            var baseInterval = intervals.TryGetValue(kind, out var configured)
                ? configured
                : TimeSpan.FromSeconds(60);

            if (!_lastAttemptAt.TryGetValue(kind, out var lastAttempt))
            {
                tasks.Add(RefreshProviderAsync(kind, force: false, cancellationToken));
                continue;
            }

            var current = GetSnapshot(kind);
            var effectiveInterval = ComputeEffectiveInterval(baseInterval, current.State, _consecutiveErrors.GetValueOrDefault(kind));
            if ((now - lastAttempt) >= effectiveInterval)
            {
                tasks.Add(RefreshProviderAsync(kind, force: false, cancellationToken));
            }
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    public async Task RefreshStaleAsync(TimeSpan minAge, CancellationToken cancellationToken)
    {
        var now = _clock();
        var tasks = new List<Task>();

        foreach (var kind in _providers.Keys)
        {
            var current = GetSnapshot(kind);
            if (current.State == ProviderState.Unconfigured)
            {
                continue;
            }

            var reference = current.UpdatedAt ?? (_lastAttemptAt.TryGetValue(kind, out var attempted) ? attempted : (DateTimeOffset?)null);
            var isStale = reference is null || (now - reference.Value) >= minAge;
            if (isStale)
            {
                tasks.Add(RefreshProviderAsync(kind, force: true, cancellationToken));
            }
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    public async Task<QuotaSnapshot> RefreshProviderAsync(ProviderKind kind, bool force, CancellationToken cancellationToken)
    {
        if (!_providers.TryGetValue(kind, out var provider))
        {
            return GetSnapshot(kind);
        }

        var gate = _locks[kind];
        if (!await gate.WaitAsync(force ? 100 : 0, cancellationToken))
        {
            return GetSnapshot(kind);
        }

        try
        {
            _lastAttemptAt[kind] = _clock();
            QuotaSnapshot fresh;
            try
            {
                fresh = await provider.FetchAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                fresh = new QuotaSnapshot(
                    kind,
                    QuotaSnapshot.GetDefaultDisplayName(kind),
                    ProviderState.Error,
                    StatusMessage: ex.Message);
            }

            if (fresh.State == ProviderState.Error)
            {
                _consecutiveErrors.AddOrUpdate(kind, 1, (_, prev) => Math.Min(prev + 1, 6));
            }
            else
            {
                _consecutiveErrors[kind] = 0;
            }

            var previous = GetSnapshot(kind);
            var merged = MergeWithCache(previous, fresh);
            _snapshots[kind] = merged;
            SnapshotUpdated?.Invoke(merged);
            return merged;
        }
        finally
        {
            gate.Release();
        }
    }

    private static TimeSpan ComputeEffectiveInterval(TimeSpan baseInterval, ProviderState state, int consecutiveErrors)
    {
        if (state == ProviderState.Unconfigured)
        {
            return TimeSpan.FromMinutes(10);
        }

        if (consecutiveErrors <= 0)
        {
            return baseInterval;
        }

        var multiplier = Math.Pow(2, Math.Min(consecutiveErrors, 4));
        var seconds = Math.Min(600.0, baseInterval.TotalSeconds * multiplier);
        return TimeSpan.FromSeconds(Math.Max(baseInterval.TotalSeconds, seconds));
    }

    private static QuotaSnapshot MergeWithCache(QuotaSnapshot previous, QuotaSnapshot fresh)
    {
        if (fresh.State == ProviderState.Error && previous.HasData)
        {
            return previous with
            {
                State = ProviderState.Stale,
                StatusMessage = string.IsNullOrWhiteSpace(fresh.StatusMessage)
                    ? "同步失败，显示缓存数据"
                    : $"缓存数据 · {fresh.StatusMessage}"
            };
        }

        return fresh;
    }
}
