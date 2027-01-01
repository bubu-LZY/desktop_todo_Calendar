using System;
using System.Runtime.InteropServices;
using System.Text;
using MicaAgenda.App.Helpers;

namespace MicaAgenda.Desktop.Services;

/// <summary>
/// 桌面挂件的 Win32 外观辅助（不再是"置底 Z 序管理器"）。
///
/// <para>真正的桌面层由 <see cref="DesktopLayer"/> 负责（SetParent 到桌面宿主）；
/// 这里只保留与层级无关的三件事：去掉标题栏系统按钮 / 任务栏按钮、
/// 监听窗口几何变化以便落盘、以及关机前同步保存位置。
/// 原先的 200ms 全系统 Z 序扫描、前台事件钩子、ShowDesktop 还原重试全部移除 ——
/// 挂在桌面宿主下的子窗口本身就不会被 Win+D 收走，那些轮询纯属卡顿来源。</para>
/// </summary>
public static class DesktopEmbedService
{
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    private const int GwlExstyle = -20;
    private const int GwlStyle = -16;
    private const int GwlWndproc = -4;

    private const long WsExToolwindow = 0x00000080;
    private const long WsExAppwindow = 0x00040000;
    private const long WsExNoactivate = 0x08000000;
    private const int WsSysmenu = 0x00080000;
    private const int WsMinimizebox = 0x00020000;

    private const uint WmSyscommand = 0x0112;
    private const uint WmSize = 0x0005;
    private const int ScMinimize = 0xF020;
    private const int SizeMinimized = 1;

    private const uint WmQueryendsession = 0x0011;
    private const uint WmEndsession = 0x0016;

    private const uint EventObjectLocationchange = 0x800B;
    private const uint WineventOutofcontext = 0x0000;
    private const int ClassNameCapacity = 64;

    /// <summary>托盘主动隐藏时置位，避免窗口过程把最小化消息吞掉。</summary>
    public static bool SuppressAutoRestore { get; set; }

    /// <summary>不再抢前台：桌面层窗口永远不请求激活。</summary>
    public static void AllowForegroundHandoff()
    {
    }

    /// <summary>不进任务栏 / Alt+Tab。</summary>
    public static void HideFromTaskbar(IntPtr handle)
    {
        if (!IsWindows || handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, GwlExstyle).ToInt64();
        var desired = (style | WsExToolwindow) & ~WsExAppwindow;
        if (desired != style)
        {
            SetWindowLongPtr(handle, GwlExstyle, new IntPtr(desired));
        }
    }

    /// <summary>静息态禁止激活；输入框获得焦点时由 <see cref="DesktopLayer.FocusForInput"/> 临时摘掉。</summary>
    public static void SetNoActivateStyle(IntPtr handle, bool noActivate)
        => DesktopLayer.SetNoActivateStyle(handle, noActivate);

    /// <summary>彻底去掉右上角系统按钮（含「×」和最小化）。</summary>
    public static void RemoveCaptionButtons(IntPtr handle)
    {
        if (!IsWindows || handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, GwlStyle).ToInt64();
        var desired = style & ~(WsSysmenu | WsMinimizebox);
        if (desired != style)
        {
            SetWindowLongPtr(handle, GwlStyle, new IntPtr(desired));
        }
    }

    /// <summary>
    /// 按进程找本程序的 Avalonia 主窗。
    /// 6.1.3 起窗口是锚定在桌面宿主正上方的顶层窗口，<c>EnumWindows</c> 直接就能找到；
    /// 保留桌面宿主子窗口的兜底扫描，兼容从旧版本升级后尚未完成迁移的瞬间。
    /// </summary>
    public static IntPtr FindOwnMainWindow()
    {
        if (!IsWindows)
        {
            return IntPtr.Zero;
        }

        var pid = GetCurrentProcessId();
        var found = IntPtr.Zero;

        try
        {
            EnumWindows((handle, _) =>
            {
                if (OwnsAndIsAvaloniaWindow(handle, pid))
                {
                    found = handle;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            if (found == IntPtr.Zero)
            {
                var host = DesktopLayer.Host;
                if (host != IntPtr.Zero)
                {
                    EnumChildWindows(host, (handle, _) =>
                    {
                        if (OwnsAndIsAvaloniaWindow(handle, pid))
                        {
                            found = handle;
                            return false;
                        }

                        return true;
                    }, IntPtr.Zero);
                }
            }
        }
        catch
        {
            return IntPtr.Zero;
        }

        return found;
    }

    private static bool OwnsAndIsAvaloniaWindow(IntPtr handle, uint pid)
    {
        GetWindowThreadProcessId(handle, out var processId);
        if (processId != pid)
        {
            return false;
        }

        var buffer = new StringBuilder(ClassNameCapacity);
        if (GetClassName(handle, buffer, buffer.Capacity) <= 0)
        {
            return false;
        }

        var name = buffer.ToString();
        return name.StartsWith("Avalonia-", StringComparison.Ordinal)
               && !name.StartsWith("AvaloniaSimpleWindow", StringComparison.Ordinal)
               && !name.StartsWith("AvaloniaMessageWindow", StringComparison.Ordinal);
    }

    // ===== 关机 / 重启前同步落盘 =====

    private static IntPtr _guardedHandle;
    private static IntPtr _originalWndProc;
    private static WndProcDelegate? _wndProcKeepAlive;
    private static Action? _sessionEnding;
    private static bool _sessionEndingNotified;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public static void InstallSessionEndWatch(Action onSessionEnding)
    {
        if (!IsWindows)
        {
            return;
        }

        _sessionEnding = onSessionEnding;
        var hwnd = FindOwnMainWindow();
        if (hwnd == IntPtr.Zero || hwnd == _guardedHandle)
        {
            return;
        }

        _wndProcKeepAlive = WndProc;
        var newProc = Marshal.GetFunctionPointerForDelegate(_wndProcKeepAlive);
        var previous = IntPtr.Size == 8
            ? SetWindowLongPtr(hwnd, GwlWndproc, newProc)
            : new IntPtr(SetWindowLong32(hwnd, GwlWndproc, newProc.ToInt32()));

        if (previous != IntPtr.Zero)
        {
            _originalWndProc = previous;
            _guardedHandle = hwnd;
        }
        else
        {
            _wndProcKeepAlive = null;
        }
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WmQueryendsession || msg == WmEndsession)
            {
                if (msg != WmEndsession || wParam != IntPtr.Zero)
                {
                    if (!_sessionEndingNotified)
                    {
                        _sessionEndingNotified = true;
                        _sessionEnding?.Invoke();
                    }
                }
            }

            if (!SuppressAutoRestore
                && (msg == WmSyscommand && (wParam.ToInt64() & 0xFFF0) == ScMinimize
                    || msg == WmSize && (wParam.ToInt64() & 0xFFFF) == SizeMinimized))
            {
                return IntPtr.Zero;
            }
        }
        catch
        {
            // 窗口过程绝不能把异常抛过 native 边界。
        }

        return _originalWndProc != IntPtr.Zero
            ? CallWindowProc(_originalWndProc, hWnd, msg, wParam, lParam)
            : DefWindowProc(hWnd, msg, wParam, lParam);
    }

    // ===== 窗口几何变化监听（落盘用）=====

    private static IntPtr _moveHook;
    private static IntPtr _watchedWindow;
    private static Action<int, int>? _moved;
    private static WinEventProc? _moveHookProc;

    public static void InstallWindowMoveWatch(IntPtr handle, Action<int, int> onMoved)
    {
        if (!IsWindows || handle == IntPtr.Zero)
        {
            return;
        }

        _moved = onMoved;
        if (_moveHook != IntPtr.Zero && _watchedWindow == handle)
        {
            return;
        }

        if (_moveHook != IntPtr.Zero)
        {
            UnhookWinEvent(_moveHook);
        }

        _watchedWindow = handle;
        _moveHookProc = OnWindowLocationChanged;
        _moveHook = SetWinEventHook(
            EventObjectLocationchange, EventObjectLocationchange,
            IntPtr.Zero, _moveHookProc, 0, 0, WineventOutofcontext);

        if (_moveHook == IntPtr.Zero)
        {
            _moveHookProc = null;
            _watchedWindow = IntPtr.Zero;
        }
    }

    private static void OnWindowLocationChanged(
        IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time)
    {
        try
        {
            if (idObject != 0 || hwnd == IntPtr.Zero || hwnd != _watchedWindow)
            {
                return;
            }

            if (GetWindowRect(hwnd, out var rect))
            {
                _moved?.Invoke(rect.Left, rect.Top);
            }
        }
        catch
        {
            // 同窗口过程：不能让异常穿过 native 边界。
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int value);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProc(IntPtr prev, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "EnumWindows", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "EnumChildWindows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcessId")]
    private static extern uint GetCurrentProcessId();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    private delegate void WinEventProc(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime);
}
