using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using MicaAgenda.App.Helpers;

namespace MicaAgenda.App.Services;

/// <summary>
/// 桌面挂件的层级锚定（WPF 遗留宿主，与 Avalonia 宿主 <c>MicaAgenda.Desktop.Services.DesktopLayer</c> 保持同构）：
/// 把日历窗口做成<b>顶层窗口</b>，再用 <c>SetWindowPos(hwnd, host, ...)</c>
/// 精确插在桌面宿主（带 <c>SHELLDLL_DefView</c> 的 WorkerW / Progman）<b>正上方</b>。
///
/// <para>6.1.3 起不再 <c>SetParent</c> 成桌面宿主的子窗口：分层子窗口与桌面图标层
/// （SHELLDLL_DefView / 酷呆桌面 <c>_cls_desk_</c>）互为兄弟时会互相裁剪，
/// 透明边框会采到图标像素；顶层窗口交给 DWM 统一合成，彻底消除打架与残片。</para>
/// </summary>
internal static class DesktopLayer
{
    private static IntPtr _host;
    private static ushort _taskbarCreatedMessage;

    /// <summary>桌面宿主换过几次。Explorer 重启会销毁旧宿主，必须重新锚定。</summary>
    public static int Generation { get; private set; }

    /// <summary>桌面宿主句柄（找不到时返回 <see cref="IntPtr.Zero"/>）。</summary>
    public static IntPtr Host => FindHost();

    /// <summary>
    /// 找一个能当锚点的桌面窗口：优先带 SHELLDLL_DefView 的 WorkerW，其次 Progman，
    /// 最后才走 0x052C 催生 WorkerW 的老路。
    /// </summary>
    private static IntPtr FindHost()
    {
        if (_host != IntPtr.Zero && IsWindow(_host))
        {
            return _host;
        }

        var previous = _host;
        _host = IntPtr.Zero;

        var found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!ClassIs(window, WorkerWClass))
            {
                return true;
            }

            if (FindWindowEx(window, IntPtr.Zero, DefViewClass, null) == IntPtr.Zero)
            {
                return true;
            }

            found = window;
            return false;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero)
        {
            var progman = FindWindow(ProgmanClass, null);
            if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, DefViewClass, null) != IntPtr.Zero)
            {
                found = progman;
            }
            else if (progman != IntPtr.Zero)
            {
                SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), SmtoNormal, 800, out _);
                EnumWindows((window, _) =>
                {
                    if (!ClassIs(window, WorkerWClass)
                        || FindWindowEx(window, IntPtr.Zero, DefViewClass, null) == IntPtr.Zero)
                    {
                        return true;
                    }

                    found = window;
                    return false;
                }, IntPtr.Zero);
            }
        }

        _host = found;
        if (found != IntPtr.Zero && found != previous && previous != IntPtr.Zero)
        {
            Generation++;
            AppLog.Error(null, $"DesktopLayer: 桌面宿主已更换 0x{previous.ToInt64():X} → 0x{found.ToInt64():X}");
            _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        }

        return found;
    }

    /// <summary>
    /// 把窗口锚定在桌面宿主正上方（顶层窗口，不设父窗口）。
    /// 升级时把遗留的 <c>WS_CHILD</c> 子窗口挂载平滑迁回顶层。
    /// </summary>
    public static bool Attach(IntPtr hwnd, Window window, out string reason)
    {
        reason = string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            reason = "非 Windows 平台不支持嵌入桌面";
            return false;
        }

        if (hwnd == IntPtr.Zero)
        {
            reason = "窗口句柄还没建出来";
            return false;
        }

        var host = FindHost();
        if (host == IntPtr.Zero)
        {
            reason = "找不到桌面宿主（Progman / WorkerW 都没有 SHELLDLL_DefView）";
            return false;
        }

        if (GetParent(hwnd) != IntPtr.Zero)
        {
            Detach(hwnd, window, CurrentScreenPosition(hwnd));
        }

        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        if ((style & WsChild) != 0)
        {
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style & ~WsChild));
        }

        GetWindowRect(hwnd, out var rect);
        var width = Math.Max(60, rect.Right - rect.Left);
        var height = Math.Max(40, rect.Bottom - rect.Top);

        // hWndInsertAfter = host → 顶层 Z 序紧贴桌面宿主之上：图标之上、普通窗口之下。
        SetWindowPos(hwnd, host, rect.Left, rect.Top, width, height,
            SwpNoActivate | SwpShowWindow | SwpFrameChanged);

        SetNoActivateStyle(hwnd, true);
        HideFromTaskbar(hwnd);

        if (!IsWindowVisible(hwnd))
        {
            reason = "锚定之后窗口不可见";
            return false;
        }

        reason = $"已锚定在 {ClassOf(host)}(0x{host.ToInt64():X}) 之上";
        return true;
    }

    /// <summary>
    /// 幂等地保证窗口锚定在桌面宿主正上方：宿主换了 / 窗口被抬升 / 遗留子窗口挂载，
    /// 低频巡检时调一次就能自愈。绝不抬到普通窗口之上。
    /// </summary>
    public static bool EnsureAttached(IntPtr hwnd, Window window, out string reason)
    {
        if (!OperatingSystem.IsWindows())
        {
            reason = "非 Windows";
            return false;
        }

        if (hwnd == IntPtr.Zero || !window.IsVisible)
        {
            reason = "句柄未就绪或窗口隐藏";
            return false;
        }

        var host = FindHost();
        if (host == IntPtr.Zero)
        {
            reason = "找不到桌面宿主";
            return false;
        }

        if (GetParent(hwnd) != IntPtr.Zero)
        {
            return Attach(hwnd, window, out reason);
        }

        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        if ((style & WsChild) != 0)
        {
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style & ~WsChild));
        }

        if (GetWindow(hwnd, GwHwndNext) != host)
        {
            SetWindowPos(hwnd, host, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }

        SetNoActivateStyle(hwnd, true);
        HideFromTaskbar(hwnd);
        reason = "已在桌面层";
        return true;
    }

    /// <summary>
    /// 兼容旧调用：把遗留的子窗口挂载摘回顶层（正常运行时窗口本就没有父窗口，直接返回）。
    /// </summary>
    public static void Detach(IntPtr hwnd, Window window, Point screenPosition, bool activate = false)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var parent = GetParent(hwnd);
        if (parent != IntPtr.Zero)
        {
            GetWindowRect(hwnd, out var rect);
            var width = Math.Max(60, rect.Right - rect.Left);
            var height = Math.Max(40, rect.Bottom - rect.Top);

            SetParent(hwnd, IntPtr.Zero);

            var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
            if ((style & WsChild) != 0)
            {
                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style & ~WsChild));
            }

            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(screenPosition.X), (int)Math.Round(screenPosition.Y),
                width, height, SwpNoZOrder | SwpNoActivate | SwpShowWindow | SwpFrameChanged);
            window.InvalidateVisual();
        }
        else
        {
            var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
            if ((style & WsChild) != 0)
            {
                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style & ~WsChild));
            }
        }

        if (activate)
        {
            SetForegroundWindow(hwnd);
        }
    }

    /// <summary>窗口现在是否锚定在桌面宿主正上方（顶层、无父窗口）。</summary>
    public static bool IsAttached(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return false;
        }

        var host = FindHost();
        return host != IntPtr.Zero
               && GetParent(hwnd) == IntPtr.Zero
               && GetWindow(hwnd, GwHwndNext) == host;
    }

    /// <summary>取窗口当前的屏幕坐标（物理像素）。</summary>
    public static Point CurrentScreenPosition(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect))
        {
            return new Point(rect.Left, rect.Top);
        }

        return new Point(0, 0);
    }

    /// <summary>切换 WS_EX_NOACTIVATE：静息态置位，点击不抢前台。</summary>
    public static void SetNoActivateStyle(IntPtr hwnd, bool noActivate)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var want = noActivate ? style | WsExNoActivate : style & ~WsExNoActivate;
        if (want != style)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(want));
        }
    }

    /// <summary>不进任务栏 / Alt+Tab（桌面挂件只从托盘找回）。</summary>
    public static void HideFromTaskbar(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var desired = (style | WsExToolWindow) & ~WsExAppWindow;
        if (desired != style)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(desired));
        }
    }

    /// <summary>输入框获得焦点时让出键盘，但不抬升窗口、不抢前台。</summary>
    public static void FocusForInput(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        SetNoActivateStyle(hwnd, false);
        try
        {
            var fg = GetForegroundWindow();
            var fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
            var ourThread = GetCurrentThreadId();

            var attached = fgThread != 0 && fgThread != ourThread
                           && AttachThreadInput(ourThread, fgThread, true);
            try
            {
                SetFocus(hwnd);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(ourThread, fgThread, false);
                }
            }

            if (GetFocus() != hwnd)
            {
                SetFocus(hwnd);
            }
        }
        catch
        {
            // 输入焦点拿不到不致命：至少 WS_EX_NOACTIVATE 已经摘掉，WPF 自己的 Focus() 还能兜底。
        }
    }

    /// <summary>注册 explorer 广播的 TaskbarCreated（用于感知桌面重建）。</summary>
    public static ushort TaskbarCreatedMessage
    {
        get
        {
            if (_taskbarCreatedMessage == 0)
            {
                _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
            }

            return _taskbarCreatedMessage;
        }
    }

    private static bool ClassIs(IntPtr hwnd, string expected)
    {
        var buffer = new StringBuilder(ClassNameCapacity);
        if (GetClassName(hwnd, buffer, buffer.Capacity) <= 0)
        {
            return false;
        }

        return buffer.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(ClassNameCapacity);
        return GetClassName(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "?";
    }

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsChild = 0x40000000;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExAppWindow = 0x00040000;
    private const long WsExNoActivate = 0x08000000;
    private const uint GwHwndNext = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint SmtoNormal = 0x0000;
    private const int ClassNameCapacity = 64;

    private const string ProgmanClass = "Progman";
    private const string WorkerWClass = "WorkerW";
    private const string DefViewClass = "SHELLDLL_DefView";

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWnd, IntPtr parent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
