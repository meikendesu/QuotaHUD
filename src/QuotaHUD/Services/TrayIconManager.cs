using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace QuotaHUD.Services;

public sealed class TrayIconManager : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _generatedIcon;
    private readonly Forms.ToolStripMenuItem _togglePillItem;
    private readonly Forms.ToolStripMenuItem _autoStartItem;

    public event Action? RefreshRequested;
    public event Action? TogglePillRequested;
    public event Action? ResetPositionRequested;
    public event Action? SettingsRequested;
    public event Action<bool>? AutoStartToggled;
    public event Action? ExitRequested;

    public TrayIconManager(bool pillVisible, bool autoStartEnabled)
    {
        _generatedIcon = CreateTrayIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("立即刷新全部额度", null, (_, _) => RefreshRequested?.Invoke());
        _togglePillItem = new Forms.ToolStripMenuItem(pillVisible ? "隐藏悬浮窗" : "显示悬浮窗", null, (_, _) => TogglePillRequested?.Invoke());
        menu.Items.Add(_togglePillItem);
        menu.Items.Add("重置悬浮窗位置", null, (_, _) => ResetPositionRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("配置数据源与设置...", null, (_, _) => SettingsRequested?.Invoke());

        _autoStartItem = new Forms.ToolStripMenuItem("开机自动启动")
        {
            Checked = autoStartEnabled,
            CheckOnClick = true
        };
        _autoStartItem.Click += (_, _) => AutoStartToggled?.Invoke(_autoStartItem.Checked);
        menu.Items.Add(_autoStartItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 QuotaHUD", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "QuotaHUD · AI 额度实时监控",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => TogglePillRequested?.Invoke();
    }

    public void UpdatePillVisibilityState(bool visible)
    {
        _togglePillItem.Text = visible ? "隐藏悬浮窗" : "显示悬浮窗";
    }

    public void UpdateAutoStartState(bool enabled)
    {
        _autoStartItem.Checked = enabled;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(255, 18, 21, 28));
            using var borderPen = new Pen(Color.FromArgb(255, 58, 66, 84), 1.5f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(borderPen, 2.5f, 2.5f, 27, 27);

            using var trackPen = new Pen(Color.FromArgb(255, 42, 48, 62), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(trackPen, 7, 7, 18, 18, 135, 270);

            using var emeraldPen = new Pen(Color.FromArgb(255, 52, 211, 153), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(emeraldPen, 7, 7, 18, 18, 135, 185);

            using var dotBrush = new SolidBrush(Color.FromArgb(255, 96, 165, 250));
            g.FillEllipse(dotBrush, 13.5f, 13.5f, 5, 5);
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _generatedIcon.Dispose();
    }
}
