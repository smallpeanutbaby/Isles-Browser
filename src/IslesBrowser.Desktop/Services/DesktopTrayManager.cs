using AwAUI.Platform;
using AwAUI.UI;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 基于 AwAUI 原生 <see cref="TrayIconProvider"/> 封装的可选系统托盘生命周期管理器（NativeAOT 安全、零自定义 Win32 P/Invoke）。
/// 当宿主平台不支持托盘图标（如无头测试或精简环境）时优雅降级为安全空操作。
/// </summary>
public sealed class DesktopTrayManager : IDisposable
{
    private readonly Action _onRestore;
    private readonly Action _onQuit;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _quitItem;
    private bool _disposed;

    /// <summary>
    /// 初始化桌面托盘图标管理器。
    /// </summary>
    /// <param name="onRestore">点击托盘图标或“显示主窗口”菜单项时的恢复回调。</param>
    /// <param name="onQuit">点击“退出”菜单项时的彻底退出回调。</param>
    public DesktopTrayManager(Action onRestore, Action onQuit)
    {
        _onRestore = onRestore ?? throw new ArgumentNullException(nameof(onRestore));
        _onQuit = onQuit ?? throw new ArgumentNullException(nameof(onQuit));
    }

    /// <summary>
    /// 获取当前托盘图标是否已创建并处于可见状态。
    /// </summary>
    public bool IsActive => _trayIcon is { IsVisible: true };

    /// <summary>
    /// 在宿主平台支持系统托盘的前提下确保托盘图标已创建并刷新本地化菜单文案。
    /// </summary>
    /// <param name="host">AwAUI 窗口宿主。</param>
    /// <param name="showLabel">“显示主窗口”本地化文案。</param>
    /// <param name="quitLabel">“退出并停止所有环境”本地化文案。</param>
    /// <returns>成功就绪返回 <see langword="true"/>，宿主不支持托盘或已释放返回 <see langword="false"/>。</returns>
    public bool EnsureVisible(UIHost? host, string showLabel, string quitLabel)
    {
        if (_disposed)
        {
            return false;
        }

        var provider = host?.Platform?.Tray;
        if (provider is null || !provider.IsSupported)
        {
            return false;
        }

        if (_trayIcon is null)
        {
            var icon = provider.Create();
            icon.Icon = BrandAssets.CreateWindowIcon();
            icon.ToolTip = "Isles Browser";
            icon.Title = "Isles Browser";
            icon.ClickBehavior = TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu;
            icon.Clicked += OnTrayActivated;
            icon.DoubleClicked += OnTrayActivated;

            _showItem = new NativeMenuItem(showLabel, OnTrayActivated);
            _quitItem = new NativeMenuItem(quitLabel, OnTrayQuit);
            var menu = new NativeMenu();
            menu.Items.Add(_showItem);
            menu.Items.Add(new NativeMenuItem { IsSeparator = true });
            menu.Items.Add(_quitItem);
            icon.Menu = menu;
            icon.IsVisible = true;
            _trayIcon = icon;
        }
        else
        {
            UpdateLabels(showLabel, quitLabel);
            _trayIcon.IsVisible = true;
        }

        return true;
    }

    /// <summary>
    /// 同步更新托盘右键菜单的本地化文案（切换中英文语言后即时生效）。
    /// </summary>
    /// <param name="showLabel">“显示主窗口”本地化文案。</param>
    /// <param name="quitLabel">“退出”本地化文案。</param>
    public void UpdateLabels(string showLabel, string quitLabel)
    {
        if (_trayIcon is null || _disposed)
        {
            return;
        }

        if (_showItem is not null)
        {
            _showItem.Text = showLabel;
        }

        if (_quitItem is not null)
        {
            _quitItem.Text = quitLabel;
        }

        _trayIcon.Menu?.NotifyChanged();
    }

    /// <summary>
    /// 将主窗口隐藏至系统托盘（仅当平台支持并成功显示托盘图标时返回 <see langword="true"/>）。
    /// </summary>
    /// <param name="host">AwAUI 窗口宿主。</param>
    /// <param name="showLabel">“显示主窗口”本地化文案。</param>
    /// <param name="quitLabel">“退出”本地化文案。</param>
    /// <returns>成功隐藏至托盘返回 <see langword="true"/>，否则返回 <see langword="false"/>（调用方应执行正常关闭）。</returns>
    public bool TryHideWindowToTray(UIHost? host, string showLabel, string quitLabel)
    {
        if (host?.Window is null || !EnsureVisible(host, showLabel, quitLabel))
        {
            return false;
        }

        host.Window.Hide();
        return true;
    }

    /// <summary>
    /// 从系统托盘恢复并激活主窗口。
    /// </summary>
    /// <param name="host">AwAUI 窗口宿主。</param>
    public static void RestoreWindow(UIHost? host)
    {
        var window = host?.Window;
        if (window is null)
        {
            return;
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.SetWindowState(WindowState.Normal);
        }

        window.Activate();
    }

    /// <summary>
    /// 隐藏并释放底层原生系统托盘图标。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var icon = Interlocked.Exchange(ref _trayIcon, null);
        if (icon is not null)
        {
            icon.Clicked -= OnTrayActivated;
            icon.DoubleClicked -= OnTrayActivated;
            try
            {
                icon.IsVisible = false;
            }
            catch
            {
                // 忽略窗口关闭阶段平台托盘隐藏异常，确保仍调用 Dispose 释放句柄。
            }

            icon.Dispose();
        }
    }

    /// <summary>触发恢复主窗口回调。</summary>
    private void OnTrayActivated() => _onRestore();

    /// <summary>触发彻底退出回调。</summary>
    private void OnTrayQuit() => _onQuit();
}
