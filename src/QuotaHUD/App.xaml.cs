using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using QuotaHUD.Models;
using QuotaHUD.Services;
using QuotaHUD.Services.Providers;
using QuotaHUD.ViewModels;
using QuotaHUD.Views;

namespace QuotaHUD;

public partial class App : System.Windows.Application
{
    private Mutex? _instanceMutex;
    private HttpClient? _httpClient;
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private CodexQuotaProvider? _codexProvider;
    private QuotaCoordinator? _coordinator;
    private MainViewModel? _viewModel;
    private FloatingPillWindow? _pillWindow;
    private QuotaFlyoutWindow? _flyoutWindow;
    private SettingsWindow? _settingsWindow;
    private TrayIconManager? _trayIcon;
    private DispatcherTimer? _uiTickTimer;
    private DispatcherTimer? _pollTimer;
    private DispatcherTimer? _startupTrimTimer;
    private readonly CancellationTokenSource _appCts = new();

    // Cached decrypted secrets to avoid repeated DPAPI / LSASS RPC calls on every poll.
    private string? _cachedDeepSeekKey;
    private string? _cachedWorkBuddyAuthToken;
    private string? _cachedWorkBuddyGatewayKey;
    private bool _isSessionLocked;

    static App()
    {
        // Avoid loading ~170 MB of GPU driver / D3D9 shader compiler DLLs for a tiny static HUD widget.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, name: @"Local\QuotaHUD_SingleInstance_v1", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        RefreshCachedSecrets();

        var socketsHandler = new SocketsHttpHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 2
        };
        _httpClient = new HttpClient(socketsHandler);

        var agyProvider = new AntigravityQuotaProvider(() => _settings.AgyCliPath);
        _codexProvider = new CodexQuotaProvider(() => _settings.CodexCliPath, () => _settings.CodexSessionsPath);
        var deepSeekProvider = new DeepSeekQuotaProvider(_httpClient, () =>
            _cachedDeepSeekKey ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));
        var workBuddyProvider = new WorkBuddyQuotaProvider(_httpClient, () => new WorkBuddyProviderConfig(
            _settings.WorkBuddyMode,
            _cachedWorkBuddyAuthToken,
            _settings.WorkBuddyAccountUid,
            _settings.WorkBuddyGatewayUrl,
            _cachedWorkBuddyGatewayKey));

        _coordinator = new QuotaCoordinator([agyProvider, _codexProvider, deepSeekProvider, workBuddyProvider]);
        _viewModel = new MainViewModel();

        _coordinator.SnapshotUpdated += snapshot =>
        {
            Dispatcher.BeginInvoke(() => _viewModel.UpdateSnapshot(snapshot));
        };

        // Zero-process-spawn instant local JSONL tail update whenever Codex writes a session turn.
        _codexProvider.LocalSessionChanged += () =>
        {
            if (_isSessionLocked)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                var fast = _codexProvider.ReadLocalSnapshotFast();
                if (fast.HasData)
                {
                    _coordinator.PublishSnapshot(fast);
                }
            });
        };

        _pillWindow = new FloatingPillWindow(_viewModel)
        {
            Opacity = Math.Clamp(_settings.PillOpacity, 0.6, 1.0)
        };

        WirePillEvents();
        InitializeTray();

        // Position pill cleanly before showing.
        if (double.IsNaN(_settings.WindowLeft) || double.IsNaN(_settings.WindowTop))
        {
            _pillWindow.Loaded += (_, _) => _pillWindow.MoveToDefaultTopRight(persist: true);
        }
        else
        {
            _pillWindow.Left = _settings.WindowLeft;
            _pillWindow.Top = _settings.WindowTop;
            _pillWindow.Loaded += (_, _) => _pillWindow.SnapToNearestEdge(persist: false);
        }

        if (_settings.PillVisible)
        {
            _pillWindow.Show();
        }

        // UI countdown timer runs ONLY while the flyout is visible (0% idle UI CPU).
        _uiTickTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _uiTickTimer.Tick += (_, _) => _viewModel.Tick();

        // Scheduler tick checks per-provider due intervals with exponential error backoff.
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _pollTimer.Tick += async (_, _) => await RefreshDueSafeAsync();
        _pollTimer.Start();

        SystemEvents.SessionSwitch += OnSystemSessionSwitch;

        // Instant local Codex seed (<2 ms) + initial parallel fetch.
        _ = Task.Run(() =>
        {
            var fast = _codexProvider.ReadLocalSnapshotFast();
            if (fast.HasData)
            {
                _coordinator.PublishSnapshot(fast);
            }
        });
        _ = RefreshAllSafeAsync(force: true, forceCodexRpc: true);

        // One-time gentle GC compaction after initial startup settles.
        _startupTrimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromSeconds(14)
        };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer.Stop();
            TrimManagedMemoryGentle();
        };
        _startupTrimTimer.Start();
    }

    private void RefreshCachedSecrets()
    {
        _cachedDeepSeekKey = DpapiProtector.Unprotect(_settings.DeepSeekApiKeyProtected);
        _cachedWorkBuddyAuthToken = DpapiProtector.Unprotect(_settings.WorkBuddyAuthTokenProtected);
        _cachedWorkBuddyGatewayKey = DpapiProtector.Unprotect(_settings.WorkBuddyGatewayKeyProtected);
    }

    private Dictionary<ProviderKind, TimeSpan> BuildPollIntervals()
    {
        // Enforce a safe minimum CLI floor for agy (~6.8s/call) so background polling stays whisper-quiet.
        var agySecs = Math.Clamp(_settings.AntigravityPollSeconds, 60, 3600);
        var codexSecs = Math.Clamp(_settings.CodexPollSeconds, 30, 3600);
        var dsSecs = Math.Clamp(_settings.DeepSeekPollSeconds, 30, 3600);
        var wbSecs = Math.Clamp(_settings.WorkBuddyPollSeconds, 30, 3600);

        return new Dictionary<ProviderKind, TimeSpan>
        {
            [ProviderKind.Antigravity] = TimeSpan.FromSeconds(agySecs),
            [ProviderKind.Codex] = TimeSpan.FromSeconds(codexSecs),
            [ProviderKind.DeepSeek] = TimeSpan.FromSeconds(dsSecs),
            [ProviderKind.WorkBuddy] = TimeSpan.FromSeconds(wbSecs)
        };
    }

    private QuotaFlyoutWindow EnsureFlyoutWindow()
    {
        if (_flyoutWindow is not null)
        {
            return _flyoutWindow;
        }

        _flyoutWindow = new QuotaFlyoutWindow(_viewModel!);
        _flyoutWindow.FlyoutMouseEntered += () => _pillWindow?.CancelPendingClose();
        _flyoutWindow.FlyoutMouseLeft += () => _pillWindow?.ScheduleCloseCheck();
        _flyoutWindow.RefreshRequested += () => _ = RefreshAllSafeAsync(force: true, forceCodexRpc: true);
        _flyoutWindow.SettingsRequested += OpenSettings;
        _flyoutWindow.VisibilityStateChanged += visible =>
        {
            if (visible)
            {
                _viewModel?.Tick();
                _uiTickTimer?.Start();
            }
            else
            {
                _uiTickTimer?.Stop();
            }
        };

        return _flyoutWindow;
    }

    private void WirePillEvents()
    {
        if (_pillWindow is null || _viewModel is null)
        {
            return;
        }

        _pillWindow.HoverEntered += () =>
        {
            var flyout = EnsureFlyoutWindow();
            flyout.ShowAnchoredTo(_pillWindow);
            _ = RefreshStaleOnHoverAsync();
        };

        _pillWindow.HoverExited += () =>
        {
            if (_flyoutWindow is not null && !_flyoutWindow.IsPointerInside && !_viewModel.IsPinned)
            {
                _flyoutWindow.HideFlyout();
            }
        };

        _pillWindow.PositionCommitted += (left, top) =>
        {
            _settings.WindowLeft = left;
            _settings.WindowTop = top;
            _settingsStore?.Save(_settings);

            if (_flyoutWindow is { IsVisible: true })
            {
                _flyoutWindow.ShowAnchoredTo(_pillWindow);
            }
        };

        _pillWindow.RefreshRequested += () => _ = RefreshAllSafeAsync(force: true, forceCodexRpc: true);
        _pillWindow.SettingsRequested += OpenSettings;
        _pillWindow.ResetPositionRequested += ResetPillPosition;
        _pillWindow.HideRequested += TogglePillVisibility;
        _pillWindow.ExitRequested += ExitApplication;
    }

    private void InitializeTray()
    {
        _trayIcon = new TrayIconManager(_settings.PillVisible, _settings.AutoStart || AutoStartService.IsEnabled());
        _trayIcon.RefreshRequested += () => Dispatcher.Invoke(() => _ = RefreshAllSafeAsync(force: true, forceCodexRpc: true));
        _trayIcon.TogglePillRequested += () => Dispatcher.Invoke(TogglePillVisibility);
        _trayIcon.ResetPositionRequested += () => Dispatcher.Invoke(ResetPillPosition);
        _trayIcon.SettingsRequested += () => Dispatcher.Invoke(OpenSettings);
        _trayIcon.AutoStartToggled += enabled => Dispatcher.Invoke(() =>
        {
            _settings.AutoStart = enabled;
            AutoStartService.SetEnabled(enabled);
            _settingsStore?.Save(_settings);
        });
        _trayIcon.ExitRequested += () => Dispatcher.Invoke(ExitApplication);
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
            Dispatcher.BeginInvoke(() => _uiTickTimer?.Stop());
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            Dispatcher.BeginInvoke(() =>
            {
                if (_flyoutWindow is { IsVisible: true })
                {
                    _viewModel?.Tick();
                    _uiTickTimer?.Start();
                }

                _ = RefreshDueSafeAsync();
            });
        }
    }

    private async Task RefreshDueSafeAsync()
    {
        if (_coordinator is null || _isSessionLocked)
        {
            return;
        }

        try
        {
            await _coordinator.RefreshDueAsync(BuildPollIntervals(), _appCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task RefreshAllSafeAsync(bool force, bool forceCodexRpc)
    {
        if (_coordinator is null || _viewModel is null)
        {
            return;
        }

        if (forceCodexRpc)
        {
            _codexProvider?.RequestLiveRpcOnNextFetch();
        }

        _viewModel.IsRefreshing = true;
        try
        {
            await _coordinator.RefreshAllAsync(force, _appCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            _viewModel.IsRefreshing = false;
        }
    }

    private async Task RefreshStaleOnHoverAsync()
    {
        if (_coordinator is null)
        {
            return;
        }

        try
        {
            await _coordinator.RefreshStaleAsync(TimeSpan.FromSeconds(30), _appCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private void TogglePillVisibility()
    {
        if (_pillWindow is null)
        {
            return;
        }

        if (_pillWindow.IsVisible)
        {
            _flyoutWindow?.HideFlyout();
            _pillWindow.Hide();
            _settings.PillVisible = false;
        }
        else
        {
            _pillWindow.Show();
            _pillWindow.SnapToNearestEdge(persist: false);
            _settings.PillVisible = true;
        }

        _trayIcon?.UpdatePillVisibilityState(_settings.PillVisible);
        _settingsStore?.Save(_settings);
    }

    private void ResetPillPosition()
    {
        if (_pillWindow is null)
        {
            return;
        }

        if (!_pillWindow.IsVisible)
        {
            _pillWindow.Show();
            _settings.PillVisible = true;
            _trayIcon?.UpdatePillVisibilityState(true);
        }

        _pillWindow.MoveToDefaultTopRight(persist: true);
    }

    private void OpenSettings()
    {
        if (_httpClient is null)
        {
            return;
        }

        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _httpClient);
        _settingsWindow.ResetPositionRequested += ResetPillPosition;
        _settingsWindow.SettingsSaved += updated =>
        {
            _settings = updated;
            RefreshCachedSecrets();
            _settingsStore?.Save(_settings);
            AutoStartService.SetEnabled(_settings.AutoStart);
            _trayIcon?.UpdateAutoStartState(_settings.AutoStart);

            if (_pillWindow is not null)
            {
                _pillWindow.Opacity = Math.Clamp(_settings.PillOpacity, 0.6, 1.0);
            }

            _ = RefreshAllSafeAsync(force: true, forceCodexRpc: true);
        };
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            TrimManagedMemoryGentle();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private static void TrimManagedMemoryGentle()
    {
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
    }

    private void ExitApplication()
    {
        SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        _appCts.Cancel();
        _startupTrimTimer?.Stop();
        _uiTickTimer?.Stop();
        _pollTimer?.Stop();
        _flyoutWindow?.Close();
        _pillWindow?.Close();
        _settingsWindow?.Close();
        _trayIcon?.Dispose();
        _codexProvider?.Dispose();
        _httpClient?.Dispose();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        Shutdown();
    }
}
