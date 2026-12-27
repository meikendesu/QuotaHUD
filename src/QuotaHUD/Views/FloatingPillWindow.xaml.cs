using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using QuotaHUD.Interop;
using QuotaHUD.ViewModels;

namespace QuotaHUD.Views;

public partial class FloatingPillWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _closeTimer;
    private bool _isDragging;

    public event Action? HoverEntered;
    public event Action? HoverExited;
    public event Action<double, double>? PositionCommitted;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? ResetPositionRequested;
    public event Action? HideRequested;
    public event Action? ExitRequested;

    public bool IsPointerInside { get; private set; }

    public FloatingPillWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _openTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _openTimer.Tick += (_, _) =>
        {
            _openTimer.Stop();
            if (IsPointerInside && !_isDragging)
            {
                HoverEntered?.Invoke();
            }
        };

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!IsPointerInside && !_viewModel.IsPinned)
            {
                HoverExited?.Invoke();
            }
        };

        SourceInitialized += (_, _) => NativeMethods.ApplyToolWindowStyle(this, noActivate: true);
        SizeChanged += OnPillSizeChanged;
        MouseEnter += OnPillMouseEnter;
        MouseLeave += OnPillMouseLeave;
        MouseLeftButtonDown += OnPillMouseLeftButtonDown;
        MouseDoubleClick += OnPillDoubleClick;
    }

    public Rect GetOuterBounds() => new(Left, Top, ActualWidth > 0 ? ActualWidth : 228, ActualHeight > 0 ? ActualHeight : 148);

    public void CancelPendingClose()
    {
        _closeTimer.Stop();
    }

    public void ScheduleCloseCheck()
    {
        if (_viewModel.IsPinned)
        {
            return;
        }

        _closeTimer.Stop();
        _closeTimer.Start();
    }

    public void SnapToNearestEdge(bool persist = true)
    {
        var workArea = NativeMethods.GetWorkAreaForWindow(this);
        var snapped = HudLayoutCalculator.ClampAndSnapPill(GetOuterBounds(), workArea, snapMargin: 16, edgePadding: 4);
        Left = snapped.X;
        Top = snapped.Y;

        if (persist)
        {
            PositionCommitted?.Invoke(Left, Top);
        }
    }

    public void MoveToDefaultTopRight(bool persist = true)
    {
        UpdateLayout();
        var workArea = NativeMethods.GetWorkAreaForWindow(this);
        var width = ActualWidth > 0 ? ActualWidth : 228;
        Left = Math.Round(workArea.Right - width - 10);
        Top = Math.Round(workArea.Top + 48);

        if (persist)
        {
            PositionCommitted?.Invoke(Left, Top);
        }
    }

    private void OnPillSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _isDragging || double.IsNaN(Left) || double.IsNaN(Top))
        {
            return;
        }

        var workArea = NativeMethods.GetWorkAreaForWindow(this);
        var adjusted = HudLayoutCalculator.KeepWithinWorkAreaOnResize(
            Left,
            Top,
            e.PreviousSize.Width,
            e.NewSize.Width,
            e.NewSize.Height,
            workArea,
            edgePadding: 10);

        if (Math.Abs(adjusted.X - Left) > 0.5 || Math.Abs(adjusted.Y - Top) > 0.5)
        {
            Left = adjusted.X;
            Top = adjusted.Y;
            PositionCommitted?.Invoke(Left, Top);
        }
    }

    private void OnPillMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        IsPointerInside = true;
        _closeTimer.Stop();
        if (!_isDragging)
        {
            _openTimer.Stop();
            _openTimer.Start();
        }
    }

    private void OnPillMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        IsPointerInside = false;
        _openTimer.Stop();
        ScheduleCloseCheck();
    }

    private void OnPillMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            return;
        }

        _isDragging = true;
        _openTimer.Stop();
        if (!_viewModel.IsPinned)
        {
            HoverExited?.Invoke();
        }

        try
        {
            DragMove();
        }
        catch
        {
            // Ignore drag cancellation if mouse button released early.
        }
        finally
        {
            _isDragging = false;
            SnapToNearestEdge(persist: true);
        }
    }

    private void OnPillDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsPinned = !_viewModel.IsPinned;
        PinMenuItem.IsChecked = _viewModel.IsPinned;
        if (_viewModel.IsPinned)
        {
            HoverEntered?.Invoke();
        }
        else if (!IsPointerInside)
        {
            HoverExited?.Invoke();
        }
    }

    private void OnContextRefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void OnContextPinClick(object sender, RoutedEventArgs e)
    {
        _viewModel.IsPinned = PinMenuItem.IsChecked;
        if (_viewModel.IsPinned)
        {
            HoverEntered?.Invoke();
        }
        else
        {
            HoverExited?.Invoke();
        }
    }

    private void OnContextSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void OnContextResetPositionClick(object sender, RoutedEventArgs e) => ResetPositionRequested?.Invoke();
    private void OnContextHideClick(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void OnContextExitClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
}
