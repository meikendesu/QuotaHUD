using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Animation;
using QuotaHUD.Interop;
using QuotaHUD.Services.Providers;
using QuotaHUD.ViewModels;

namespace QuotaHUD.Views;

public partial class QuotaFlyoutWindow : Window
{
    private readonly MainViewModel _viewModel;

    public event Action? FlyoutMouseEntered;
    public event Action? FlyoutMouseLeft;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action<bool>? VisibilityStateChanged;

    public bool IsPointerInside { get; private set; }

    public QuotaFlyoutWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        SourceInitialized += (_, _) => NativeMethods.ApplyToolWindowStyle(this, noActivate: true);

        MouseEnter += (_, _) =>
        {
            IsPointerInside = true;
            FlyoutMouseEntered?.Invoke();
        };

        MouseLeave += (_, _) =>
        {
            IsPointerInside = false;
            FlyoutMouseLeft?.Invoke();
        };

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsPinned))
            {
                UpdatePinVisual();
            }
        };

        UpdatePinVisual();
    }

    public void ShowAnchoredTo(FloatingPillWindow pill)
    {
        // Measure off-screen height cleanly if first time showing.
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
        }

        var workArea = NativeMethods.GetWorkAreaForWindow(pill);
        var pillBounds = pill.GetOuterBounds();
        var size = new System.Windows.Size(
            ActualWidth > 0 ? ActualWidth : Width,
            ActualHeight > 0 ? ActualHeight : 430);

        var pos = HudLayoutCalculator.ComputeFlyoutPosition(pillBounds, size, workArea, gap: 2, edgePadding: 4);
        Left = pos.X;
        Top = pos.Y;

        var animateUp = pos.Y < pillBounds.Top;
        PlayOpenAnimation(animateUp);
        VisibilityStateChanged?.Invoke(true);
    }

    public void HideFlyout()
    {
        if (!IsVisible)
        {
            return;
        }

        Hide();
        VisibilityStateChanged?.Invoke(false);
    }

    private void PlayOpenAnimation(bool openingUpward)
    {
        Opacity = 1;
        var duration = TimeSpan.FromMilliseconds(145);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease };
        var slide = new DoubleAnimation(openingUpward ? 5.0 : -5.0, 0.0, duration) { EasingFunction = ease };

        RootBorder.BeginAnimation(OpacityProperty, fade);
        SlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void UpdatePinVisual()
    {
        PinIconPath.Fill = _viewModel.IsPinned
            ? StatusBrushHelper.AccentForProvider(Models.ProviderKind.Antigravity)
            : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _viewModel.IsPinned = !_viewModel.IsPinned;
        UpdatePinVisual();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnOpenWorkBuddyWebClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(WorkBuddyQuotaProvider.OfficialPlansPageUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors.
        }
    }
}
