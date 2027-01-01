using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MicaAgenda.App.Services;

/// <summary>
/// 桌面挂件 Win32 外观辅助（WPF 遗留宿主）。
///
/// <para>真正的桌面层由 <see cref="DesktopLayer"/> 负责：窗口保持顶层，用 SetWindowPos
/// 锚定在带 <c>SHELLDLL_DefView</c> 的 WorkerW / Progman 正上方，贴在壁纸与桌面图标之上、
/// 普通窗口之下。6.1.3 起不再 SetParent 成子窗口，彻底消除分层子窗口与图标层的边框合成冲突。</para>
/// <para>本类<b>不再</b>管理 Z 序，不设 <c>HWND_BOTTOM</c>，不装前台事件钩子，
/// 也不做高频全系统 Z 序扫描 —— 那些是旧版卡顿和「点击后浮起 / 置顶」的根源。</para>
/// </summary>
public static class DesktopEmbedService
{
    private const int GwlStyle = -16;
    private const int WsExAppwindow = 0x00040000;
    private const int WsSysmenu = 0x00080000;
    private const int WsMinimizebox = 0x00020000;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNosize = 0x0001;
    private const uint SwpNozorder = 0x0004;
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpFramechanged = 0x0020;

    /// <summary>托盘「隐藏」等主动收起窗口时的临时闸门（兼容旧调用）。</summary>
    public static bool SuppressAutoRestore { get; set; }

    /// <summary>把窗口挂到真正的桌面宿主上。</summary>
    public static void EmbedToDesktop(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        DesktopLayer.Attach(handle, window, out _);
    }

    /// <summary>低频保活巡检：自愈 Explorer 重启 / 宿主更换，绝不抬升窗口。</summary>
    public static void EnsureEmbedded(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        DesktopLayer.EnsureAttached(handle, window, out _);
    }

    /// <summary>从托盘唤出后确认仍在桌面层（兼容旧调用）。</summary>
    public static void SendToBottom(Window window) => EnsureEmbedded(window);

    /// <summary>不进任务栏 / Alt+Tab（桌面挂件只从托盘找回）。</summary>
    public static void HideFromTaskbar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        DesktopLayer.HideFromTaskbar(handle);
        var exStyle = GetWindowLong(handle, -20);
        exStyle &= ~WsExAppwindow;
        SetWindowLong(handle, -20, exStyle);
    }

    /// <summary>切换 <c>WS_EX_NOACTIVATE</c>：静息态置位，点击不抢前台。</summary>
    public static void SetNoActivateStyle(Window window, bool noActivate)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        DesktopLayer.SetNoActivateStyle(handle, noActivate);
    }

    /// <summary>输入框获得焦点时让出键盘焦点，但不抬升窗口、不抢前台。</summary>
    public static void FocusForInput(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        DesktopLayer.FocusForInput(handle);
    }

    /// <summary>摘掉 <c>WS_MINIMIZEBOX</c>：桌面宿主的子窗口不参与最小化。</summary>
    public static void StripMinimizeBox(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLong(handle, GwlStyle);
        var desired = style & ~WsMinimizebox & ~WsSysmenu;
        if (desired == style)
        {
            return;
        }

        SetWindowLong(handle, GwlStyle, desired);
        SetWindowPos(
            handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNomove | SwpNosize | SwpNozorder | SwpNoactivate | SwpFramechanged);
    }

    /// <summary>锁定窗口：禁止拖动 / 缩放，固定当前位置。</summary>
    public static void LockWindow(Window window)
    {
        window.ResizeMode = ResizeMode.NoResize;
    }

    // ===== 以下方法只保留签名以兼容既有调用；真正桌面层下都不再需要 =====

    /// <summary>已废弃：真正桌面层没有「压到 HWND_BOTTOM」的概念。</summary>
    public static void InstallForegroundWatch(Action onForegroundChanged) { }

    /// <summary>已废弃：桌面层子窗口不参与最小化，无需子类化窗口过程。</summary>
    public static void GuardAgainstMinimize(Window window) { }

    /// <summary>已废弃：桌面层子窗口不会被 Win+D 收走。</summary>
    public static bool RestoreIfMinimized(Window window) => false;

    /// <summary>已废弃：桌面层子窗口不会被 Win+D 收走。</summary>
    public static bool IsHiddenOrMinimized(Window window) => false;

    /// <summary>已废弃：桌面层子窗口永远在桌面图标之上、普通窗口之下，无需纠 Z 序。</summary>
    public static void KeepAboveDesktopLayer(Window window) { }

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
