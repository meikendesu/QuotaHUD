using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using QuotaHUD.Models;

namespace QuotaHUD.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class QuotaWindowItemViewModel : ObservableObject
{
    private QuotaWindow _window = null!;
    private string _label = "";
    private double _remainingPercent;
    private string _percentText = "";
    private System.Windows.Media.Brush _barBrush = StatusBrushHelper.Neutral;
    private System.Windows.Media.Brush _percentTextBrush = StatusBrushHelper.TextPrimary;
    private string _countdownText = "";

    public QuotaWindowItemViewModel(QuotaWindow window, DateTimeOffset now)
    {
        UpdateFrom(window, now);
    }

    public string Label { get => _label; private set => SetProperty(ref _label, value); }
    public double RemainingPercent { get => _remainingPercent; private set => SetProperty(ref _remainingPercent, value); }
    public string PercentText { get => _percentText; private set => SetProperty(ref _percentText, value); }
    public System.Windows.Media.Brush BarBrush { get => _barBrush; private set => SetProperty(ref _barBrush, value); }
    public System.Windows.Media.Brush PercentTextBrush { get => _percentTextBrush; private set => SetProperty(ref _percentTextBrush, value); }
    public string CountdownText { get => _countdownText; private set => SetProperty(ref _countdownText, value); }

    public void UpdateFrom(QuotaWindow window, DateTimeOffset now)
    {
        _window = window;
        Label = window.Label;
        RemainingPercent = window.ClampedRemainingPercent;
        PercentText = $"{window.ClampedRemainingPercent:0.#}%";
        BarBrush = StatusBrushHelper.ForPercent(window.ClampedRemainingPercent);
        PercentTextBrush = window.ClampedRemainingPercent switch
        {
            < 15.0 => StatusBrushHelper.Critical,
            <= 40.0 => StatusBrushHelper.Warning,
            _ => StatusBrushHelper.TextPrimary
        };
        RefreshCountdown(now);
    }

    public void RefreshCountdown(DateTimeOffset now)
    {
        var formatted = _window.FormatCountdown(now);
        CountdownText = formatted == "--" ? "" : $"↻ {formatted}";
    }
}

public sealed class PillWindowItemViewModel : ObservableObject
{
    private string _shortLabel = "";
    private double _remainingPercent;
    private string _percentText = "";
    private System.Windows.Media.Brush _barBrush = StatusBrushHelper.Neutral;
    private System.Windows.Media.Brush _textBrush = StatusBrushHelper.TextPrimary;

    public PillWindowItemViewModel(QuotaWindow window)
    {
        UpdateFrom(window);
    }

    public string ShortLabel { get => _shortLabel; private set => SetProperty(ref _shortLabel, value); }
    public double RemainingPercent { get => _remainingPercent; private set => SetProperty(ref _remainingPercent, value); }
    public string PercentText { get => _percentText; private set => SetProperty(ref _percentText, value); }
    public System.Windows.Media.Brush BarBrush { get => _barBrush; private set => SetProperty(ref _barBrush, value); }
    public System.Windows.Media.Brush TextBrush { get => _textBrush; private set => SetProperty(ref _textBrush, value); }

    public void UpdateFrom(QuotaWindow window)
    {
        ShortLabel = ExtractShortPeriod(window.Label);
        RemainingPercent = window.ClampedRemainingPercent;
        PercentText = $"{window.ClampedRemainingPercent:0}%";
        BarBrush = StatusBrushHelper.ForPercent(window.ClampedRemainingPercent);
        TextBrush = window.ClampedRemainingPercent switch
        {
            < 15.0 => StatusBrushHelper.Critical,
            <= 40.0 => StatusBrushHelper.Warning,
            _ => StatusBrushHelper.TextPrimary
        };
    }

    private static string ExtractShortPeriod(string label)
    {
        if (label.Contains("5H", StringComparison.OrdinalIgnoreCase)) return "5H";
        if (label.Contains("7D", StringComparison.OrdinalIgnoreCase)) return "7D";
        if (label.Contains("24H", StringComparison.OrdinalIgnoreCase)) return "24H";
        var parts = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : label;
    }
}

public sealed class ProviderCardViewModel : ObservableObject
{
    private QuotaSnapshot _snapshot;
    private string _title;
    private string _shortCode;
    private string _pillValue = "--";
    private System.Windows.Media.Brush _pillValueBrush = StatusBrushHelper.TextPrimary;
    private double _pillFillPercent;
    private System.Windows.Media.Brush _pillBarBrush = StatusBrushHelper.Neutral;
    private System.Windows.Media.Brush _accentBrush;
    private string? _planBadge;
    private string? _sourceNote;
    private string? _statusMessage;
    private string _primaryHeadline = "";
    private string _secondaryDetail = "";
    private double _singleBarPercent;
    private bool _showSingleBar;
    private System.Windows.Media.Brush _singleBarBrush = StatusBrushHelper.Neutral;
    private bool _hasWindows;
    private bool _hasPillWindows;
    private bool _showPillFallbackValue = true;
    private bool _hasHeadline;
    private bool _hasStatusMessage;
    private bool _isStale;
    private bool _showWebLink;

    public ProviderCardViewModel(ProviderKind kind)
    {
        Kind = kind;
        _snapshot = QuotaSnapshot.CreateLoading(kind);
        _title = QuotaSnapshot.GetDefaultDisplayName(kind);
        _shortCode = kind switch
        {
            ProviderKind.Antigravity => "AG",
            ProviderKind.Codex => "CX",
            ProviderKind.DeepSeek => "DS",
            ProviderKind.WorkBuddy => "WB",
            _ => "??"
        };
        _accentBrush = StatusBrushHelper.AccentForProvider(kind);
        ApplySnapshot(_snapshot, DateTimeOffset.UtcNow);
    }

    public ProviderKind Kind { get; }
    public ObservableCollection<QuotaWindowItemViewModel> Windows { get; } = [];
    public ObservableCollection<PillWindowItemViewModel> PillWindows { get; } = [];

    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string ShortCode { get => _shortCode; private set => SetProperty(ref _shortCode, value); }
    public string PillValue { get => _pillValue; private set => SetProperty(ref _pillValue, value); }
    public System.Windows.Media.Brush PillValueBrush { get => _pillValueBrush; private set => SetProperty(ref _pillValueBrush, value); }
    public double PillFillPercent { get => _pillFillPercent; private set => SetProperty(ref _pillFillPercent, value); }
    public System.Windows.Media.Brush PillBarBrush { get => _pillBarBrush; private set => SetProperty(ref _pillBarBrush, value); }
    public System.Windows.Media.Brush AccentBrush { get => _accentBrush; private set => SetProperty(ref _accentBrush, value); }
    public string? PlanBadge { get => _planBadge; private set => SetProperty(ref _planBadge, value); }
    public string? SourceNote { get => _sourceNote; private set => SetProperty(ref _sourceNote, value); }
    public string? StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string PrimaryHeadline { get => _primaryHeadline; private set => SetProperty(ref _primaryHeadline, value); }
    public string SecondaryDetail { get => _secondaryDetail; private set => SetProperty(ref _secondaryDetail, value); }
    public double SingleBarPercent { get => _singleBarPercent; private set => SetProperty(ref _singleBarPercent, value); }
    public bool ShowSingleBar { get => _showSingleBar; private set => SetProperty(ref _showSingleBar, value); }
    public System.Windows.Media.Brush SingleBarBrush { get => _singleBarBrush; private set => SetProperty(ref _singleBarBrush, value); }
    public bool HasWindows { get => _hasWindows; private set => SetProperty(ref _hasWindows, value); }
    public bool HasPillWindows { get => _hasPillWindows; private set => SetProperty(ref _hasPillWindows, value); }
    public bool ShowPillFallbackValue { get => _showPillFallbackValue; private set => SetProperty(ref _showPillFallbackValue, value); }
    public bool HasHeadline { get => _hasHeadline; private set => SetProperty(ref _hasHeadline, value); }
    public bool HasStatusMessage { get => _hasStatusMessage; private set => SetProperty(ref _hasStatusMessage, value); }
    public bool IsStale { get => _isStale; private set => SetProperty(ref _isStale, value); }
    public bool ShowWebLink { get => _showWebLink; private set => SetProperty(ref _showWebLink, value); }

    public DateTimeOffset? UpdatedAt => _snapshot.UpdatedAt;

    public void ApplySnapshot(QuotaSnapshot snapshot, DateTimeOffset now)
    {
        _snapshot = snapshot;
        Title = snapshot.DisplayName;
        PlanBadge = snapshot.PlanBadge;
        SourceNote = snapshot.SourceNote;
        StatusMessage = snapshot.StatusMessage;
        HasStatusMessage = !string.IsNullOrWhiteSpace(snapshot.StatusMessage);
        IsStale = snapshot.State == ProviderState.Stale;
        ShowWebLink = snapshot.Provider == ProviderKind.WorkBuddy && !snapshot.HasData;

        // Update flyout windows in-place to avoid destroying WPF visual trees on every poll.
        var targetFlyoutCount = Math.Min(snapshot.Windows.Count, 4);
        for (var i = 0; i < targetFlyoutCount; i++)
        {
            if (i < Windows.Count)
            {
                Windows[i].UpdateFrom(snapshot.Windows[i], now);
            }
            else
            {
                Windows.Add(new QuotaWindowItemViewModel(snapshot.Windows[i], now));
            }
        }

        while (Windows.Count > targetFlyoutCount)
        {
            Windows.RemoveAt(Windows.Count - 1);
        }

        // Update pill windows in-place for AG / CX.
        var pillSource = SelectPillWindows(snapshot);
        for (var i = 0; i < pillSource.Count; i++)
        {
            if (i < PillWindows.Count)
            {
                PillWindows[i].UpdateFrom(pillSource[i]);
            }
            else
            {
                PillWindows.Add(new PillWindowItemViewModel(pillSource[i]));
            }
        }

        while (PillWindows.Count > pillSource.Count)
        {
            PillWindows.RemoveAt(PillWindows.Count - 1);
        }

        HasWindows = Windows.Count > 0;
        HasPillWindows = PillWindows.Count > 0;
        ShowPillFallbackValue = !HasPillWindows;
        PillBarBrush = StatusBrushHelper.ForHealth(snapshot.HealthLevel);
        PillValueBrush = snapshot.HealthLevel switch
        {
            HealthLevel.Critical => StatusBrushHelper.Critical,
            HealthLevel.Warning => StatusBrushHelper.Warning,
            HealthLevel.Neutral => StatusBrushHelper.TextSecondary,
            _ => StatusBrushHelper.TextPrimary
        };

        if (snapshot.Windows.Count > 0)
        {
            HasHeadline = false;
            ShowSingleBar = false;
            var tightest = snapshot.TightestRemainingPercent ?? 0;
            PillValue = $"{tightest:0}%";
            PillFillPercent = tightest;
        }
        else if (snapshot.Balance is { } bal)
        {
            HasHeadline = true;
            ShowSingleBar = false;
            PrimaryHeadline = $"{bal.CurrencySymbol}{bal.TotalBalance:N2}";
            SecondaryDetail = $"充值 {bal.CurrencySymbol}{bal.ToppedUpBalance:N2} · 赠金 {bal.CurrencySymbol}{bal.GrantedBalance:N2}";
            PillValue = bal.TotalBalance >= 10000m
                ? $"{bal.CurrencySymbol}{bal.TotalBalance / 1000m:0.#}k"
                : $"{bal.CurrencySymbol}{bal.TotalBalance:N2}";
            PillFillPercent = 0;
        }
        else if (snapshot.Credits is { } credits)
        {
            HasHeadline = true;
            ShowSingleBar = false;
            var isWhole = Math.Abs(credits.Remaining - Math.Round(credits.Remaining)) < 0.005;
            PrimaryHeadline = isWhole
                ? $"{credits.Remaining:N0} 积分"
                : $"{credits.Remaining:N2} 积分";
            SecondaryDetail = !string.IsNullOrWhiteSpace(credits.BreakdownSummary)
                ? credits.BreakdownSummary
                : (credits.Total > 0 ? $"总额 {credits.Total:N0} 积分" : "中国版可用积分");

            PillValue = credits.Remaining >= 100000
                ? $"{credits.Remaining / 10000.0:0.#}万分"
                : $"{credits.Remaining:N0}分";
            PillFillPercent = 0;
        }
        else
        {
            HasHeadline = false;
            ShowSingleBar = false;
            PillValue = snapshot.State switch
            {
                ProviderState.Loading => "…",
                ProviderState.Unconfigured => "未配",
                _ => "异常"
            };
            PillFillPercent = 0;
        }
    }

    public void TickCountdown(DateTimeOffset now)
    {
        for (var i = 0; i < Windows.Count; i++)
        {
            Windows[i].RefreshCountdown(now);
        }
    }

    private static List<QuotaWindow> SelectPillWindows(QuotaSnapshot snapshot)
    {
        var selected = new List<QuotaWindow>(2);
        if (snapshot.Provider is not (ProviderKind.Antigravity or ProviderKind.Codex) || snapshot.Windows.Count == 0)
        {
            return selected;
        }

        IReadOnlyList<QuotaWindow> pool = snapshot.Windows;
        if (snapshot.Provider == ProviderKind.Antigravity)
        {
            var geminiOnly = new List<QuotaWindow>(2);
            for (var i = 0; i < snapshot.Windows.Count; i++)
            {
                if (string.Equals(snapshot.Windows[i].Group, "Gemini", StringComparison.OrdinalIgnoreCase))
                {
                    geminiOnly.Add(snapshot.Windows[i]);
                }
            }

            if (geminiOnly.Count > 0)
            {
                pool = geminiOnly;
            }
        }

        QuotaWindow? w5h = null;
        QuotaWindow? w7d = null;
        QuotaWindow? other = null;
        for (var i = 0; i < pool.Count; i++)
        {
            var w = pool[i];
            if (w5h is null && w.Label.Contains("5H", StringComparison.OrdinalIgnoreCase))
            {
                w5h = w;
            }
            else if (w7d is null && w.Label.Contains("7D", StringComparison.OrdinalIgnoreCase))
            {
                w7d = w;
            }
            else
            {
                other ??= w;
            }
        }

        if (w5h is not null) selected.Add(w5h);
        if (w7d is not null) selected.Add(w7d);
        if (selected.Count == 0 && other is not null) selected.Add(other);
        return selected;
    }
}

public sealed class MainViewModel : ObservableObject
{
    private bool _isPinned;
    private bool _isRefreshing;
    private string _lastSyncedText = "等待同步";

    public ProviderCardViewModel Antigravity { get; } = new(ProviderKind.Antigravity);
    public ProviderCardViewModel Codex { get; } = new(ProviderKind.Codex);
    public ProviderCardViewModel DeepSeek { get; } = new(ProviderKind.DeepSeek);
    public ProviderCardViewModel WorkBuddy { get; } = new(ProviderKind.WorkBuddy);

    public IReadOnlyList<ProviderCardViewModel> AllProviders { get; }

    public MainViewModel()
    {
        AllProviders = [Antigravity, Codex, DeepSeek, WorkBuddy];
    }

    public bool IsPinned
    {
        get => _isPinned;
        set => SetProperty(ref _isPinned, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    public string LastSyncedText
    {
        get => _lastSyncedText;
        private set => SetProperty(ref _lastSyncedText, value);
    }

    public void UpdateSnapshot(QuotaSnapshot snapshot)
    {
        var now = DateTimeOffset.UtcNow;
        var card = snapshot.Provider switch
        {
            ProviderKind.Antigravity => Antigravity,
            ProviderKind.Codex => Codex,
            ProviderKind.DeepSeek => DeepSeek,
            ProviderKind.WorkBuddy => WorkBuddy,
            _ => null
        };

        card?.ApplySnapshot(snapshot, now);
        RefreshRelativeTimestamps(now);
    }

    public void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < AllProviders.Count; i++)
        {
            AllProviders[i].TickCountdown(now);
        }

        RefreshRelativeTimestamps(now);
    }

    private void RefreshRelativeTimestamps(DateTimeOffset now)
    {
        DateTimeOffset latest = default;
        for (var i = 0; i < AllProviders.Count; i++)
        {
            var updated = AllProviders[i].UpdatedAt;
            if (updated.HasValue && updated.Value > latest)
            {
                latest = updated.Value;
            }
        }

        if (latest == default)
        {
            LastSyncedText = IsRefreshing ? "正在同步..." : "等待配置";
            return;
        }

        var age = now - latest;
        LastSyncedText = age.TotalSeconds < 12
            ? "刚刚更新"
            : age.TotalMinutes < 1
                ? $"{(int)age.TotalSeconds}s 前"
                : age.TotalHours < 1
                    ? $"{(int)age.TotalMinutes}m 前"
                    : $"{(int)age.TotalHours}h 前";
    }
}

public static class StatusBrushHelper
{
    public static readonly System.Windows.Media.Brush Healthy = Freeze(0x34, 0xD3, 0x99);
    public static readonly System.Windows.Media.Brush Warning = Freeze(0xFB, 0xBF, 0x24);
    public static readonly System.Windows.Media.Brush Critical = Freeze(0xF8, 0x71, 0x71);
    public static readonly System.Windows.Media.Brush Neutral = Freeze(0x5A, 0x63, 0x75);
    public static readonly System.Windows.Media.Brush TextPrimary = Freeze(0xF3, 0xF4, 0xF6);
    public static readonly System.Windows.Media.Brush TextSecondary = Freeze(0xA1, 0xA8, 0xB8);

    private static readonly System.Windows.Media.Brush AccentAg = Freeze(0x60, 0xA5, 0xFA);
    private static readonly System.Windows.Media.Brush AccentCx = Freeze(0x34, 0xD3, 0x99);
    private static readonly System.Windows.Media.Brush AccentDs = Freeze(0x81, 0x8C, 0xF8);
    private static readonly System.Windows.Media.Brush AccentWb = Freeze(0x38, 0xBD, 0xF8);

    public static System.Windows.Media.Brush ForHealth(HealthLevel level) => level switch
    {
        HealthLevel.Healthy => Healthy,
        HealthLevel.Warning => Warning,
        HealthLevel.Critical => Critical,
        _ => Neutral
    };

    public static System.Windows.Media.Brush ForPercent(double remainingPercent) => remainingPercent switch
    {
        < 15.0 => Critical,
        <= 40.0 => Warning,
        _ => Healthy
    };

    public static System.Windows.Media.Brush AccentForProvider(ProviderKind kind) => kind switch
    {
        ProviderKind.Antigravity => AccentAg,
        ProviderKind.Codex => AccentCx,
        ProviderKind.DeepSeek => AccentDs,
        ProviderKind.WorkBuddy => AccentWb,
        _ => Neutral
    };

    private static System.Windows.Media.Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
