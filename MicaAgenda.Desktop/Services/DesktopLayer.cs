using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using MicaAgenda.App.Helpers;
using MicaAgenda.App.Models;

namespace MicaAgenda.Desktop.Services;

/// <summary>
/// 真正的桌面层：把日历挂件窗口 <c>SetParent</c> 到桌面宿主窗口上，让它成为桌面的一部分
/// —— 贴在壁纸之上、任何普通窗口之下，按 Win+D /「显示桌面」时跟着桌面一起露出来。
///
/// <para>严格参照捉羊便签 <c>MicaAgenda.Notes/DesktopLayer.cs</c> 的设计：
/// 按「谁带着 <c>SHELLDLL_DefView</c> 就是桌面宿主」去找，Progman / WorkerW 都认；
/// 不加 <c>WS_EX_LAYERED</c>；Explorer 重启时宿主句柄更换，靠 <see cref="Generation"/>
/// 通知上层重建窗口。</para>
///
/// <para><b>日历挂件的适配（与便签刻意的差别）</b>：便签是"点一下抬起成普通窗口、编辑完沉回"，
/// 日历挂件<b>永久留在桌面层，绝不抬起、绝不置顶</b>。为此：</para>
/// <list type="number">
/// <item>平时给窗口加 <c>WS_EX_NOACTIVATE</c>，点击不抢前台；</item>
/// <item>有输入框拿到焦点时临时摘掉该位，并用 <c>AttachThreadInput + SetFocus</c> 把键盘交给
/// 本窗口（<b>不</b>调 <c>SetForegroundWindow</c>，顶层宿主 Progman 始终留在 Z 序底部，
/// 所以绝不会"点一下就浮到最前面"）；</item>
/// <item>拖动 / 缩放改 <c>Window.Position</c> / <c>Width/Height</c>，不走系统
/// <c>BeginMoveDrag</c>（子窗口上那条路会请求激活与抬升）。</item>
/// </list>
/// </summary>
internal static class DesktopLayer
{
    private static IntPtr _host;
    private static ushort _taskbarCreatedMessage;

    /// <summary>
    /// 桌面宿主换过几次。Explorer 重启会把 Progman 整个销毁 —— 挂在它下面的子窗口会
    /// 跟着一起销毁（Win32 的父子窗口语义），所以调用方要靠这个计数判断"窗口可能已经没了"。
    /// </summary>
    public static int Generation { get; private set; }

    /// <summary>桌面宿主句柄（找不到时返回 <see cref="IntPtr.Zero"/>）。</summary>
    public static IntPtr Host => FindHost();

    /// <summary>
    /// 找一个能当宿主的桌面窗口：优先"带 SHELLDLL_DefView 的 WorkerW"（Win10 / 旧版 Win11），
    /// 其次"带 SHELLDLL_DefView 的 Progman"（Win11 24H2 之后的 raised desktop），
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
                // 老路：让系统把桌面拆出一个 WorkerW 来。新系统上多半没反应，兜底而已。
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
            // 换了宿主 = Explorer 重启过。递增计数，让上层有机会重建窗口。
            Generation++;
            AppLog.Error(null, $"DesktopLayer: 桌面宿主已更换 0x{previous.ToInt64():X} → 0x{found.ToInt64():X}");
            _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        }

        return found;
    }

    /// <summary>
    /// 把窗口挂到桌面宿主上。<paramref name="screenRect"/> 是挂之前的屏幕矩形（物理像素）。
    /// 挂上之后窗口坐标变成宿主客户区坐标，所以要先换算；换算出界（多屏时宿主只盖住主屏）
    /// 就放弃挂载，让调用方退回普通窗口路径。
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

        if (GetParent(hwnd) == host)
        {
            reason = "已经在桌面层";
            return true;
        }

        // 已经挂在另一个（旧的）宿主上，先摘下来再重新挂，避免残留 WS_CHILD。
        if (GetParent(hwnd) != IntPtr.Zero)
        {
            Detach(hwnd, window, CurrentScreenPosition(hwnd));
        }

        GetWindowRect(hwnd, out var rect);
        var width = Math.Max(60, rect.Right - rect.Left);
        var height = Math.Max(40, rect.Bottom - rect.Top);

        // 屏幕坐标 → 宿主客户区坐标。多屏时宿主不一定盖住副屏，出界就别挂。
        var origin = new Point32 { X = rect.Left, Y = rect.Top };
        if (!ScreenToClient(host, ref origin))
        {
            reason = "坐标换算失败";
            return false;
        }

        GetClientRect(host, out var client);
        if (origin.X < -width + 20 || origin.Y < -height + 20
            || origin.X > client.Right - 20 || origin.Y > client.Bottom - 20)
        {
            reason = $"挂件不在桌面宿主覆盖范围内（{origin.X},{origin.Y} 超出 {client.Right}x{client.Bottom}）";
            return false;
        }

        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style | WsChild));

        SetParent(hwnd, host);
        if (GetParent(hwnd) != host)
        {
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style));
            reason = "SetParent 失败";
            return false;
        }

        // 排到宿主子窗口 z 序的最前面 = 在 SHELLDLL_DefView（桌面图标）之上。
        // 不能带 SWP_NOZORDER：SetParent 会把子窗口塞在最底，结果就是"画得出来但点不进去"。
        SetWindowPos(hwnd, IntPtr.Zero, origin.X, origin.Y, width, height,
            SwpNoActivate | SwpShowWindow | SwpFrameChanged);

        // 挂成别的进程的子窗口后，Avalonia 可能在 WM_SIZE 等时机重写扩展样式，补一次裁切。
        SetNoActivateStyle(hwnd, true);
        HideFromTaskbar(hwnd);

        if (!IsWindowVisible(hwnd))
        {
            Detach(hwnd, window, new PixelPoint(rect.Left, rect.Top));
            reason = "挂上之后窗口不可见";
            return false;
        }

        reason = $"已挂到 {ClassOf(host)}(0x{host.ToInt64():X})";
        return true;
    }

    /// <summary>
    /// 幂等地保证窗口挂在桌面层：宿主换了 / Avalonia 重建了原生窗口 / 挂载失败过，
    /// 低频巡检时调一次就能自愈。绝不把窗口抬到普通顶层。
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

        var parent = GetParent(hwnd);
        if (parent == host)
        {
            // 稳态：确认自己仍在桌面图标之上即可，绝不碰普通窗口的 Z 序。
            SetNoActivateStyle(hwnd, true);
            HideFromTaskbar(hwnd);
            reason = "已在桌面层";
            return true;
        }

        return Attach(hwnd, window, out reason);
    }

    /// <summary>
    /// 从桌面宿主摘回普通顶层窗口（只在窗口销毁 / 平台切换等必要时刻调用；
    /// 日常运行绝不调用，避免"点一下就置顶"）。
    /// </summary>
    public static void Detach(IntPtr hwnd, Window window, PixelPoint screenPosition, bool activate = false)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var parent = GetParent(hwnd);
        if (parent == IntPtr.Zero)
        {
            return;
        }

        GetWindowRect(hwnd, out var rect);
        var width = Math.Max(60, rect.Right - rect.Left);
        var height = Math.Max(40, rect.Bottom - rect.Top);

        // 摘离之前先让旧宿主把这块区域标记重绘：窗口从桌面层回到普通顶层之后，
        // 原来被它盖住的图标层需要补画回来（宿主句柄在 SetParent 之后就拿不到了）。
        if (IsDesktopHost(parent))
        {
            RepaintHostRegions(parent, new[] { new IntRect(rect.Left, rect.Top, rect.Right, rect.Bottom) });
        }

        SetParent(hwnd, IntPtr.Zero);

        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        if ((style & WsChild) != 0)
        {
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style & ~WsChild));
        }

        SetWindowPos(hwnd, IntPtr.Zero, screenPosition.X, screenPosition.Y, width, height,
            SwpNoZOrder | SwpNoActivate | SwpShowWindow | SwpFrameChanged);

        if (activate)
        {
            SetForegroundWindow(hwnd);
        }

        window.InvalidateVisual();
    }

    /// <summary>
    /// 桌面层加固：窗口移动 / 缩放之后，把「原来盖住、现在不再盖住」的区域通知桌面宿主重画。
    ///
    /// <para>为什么需要：日历是桌面宿主的 WS_CHILD 子窗口，和桌面图标层（SHELLDLL_DefView，
    /// 以及酷呆桌面这类接管了图标层的第三方窗口）互为兄弟。Win32 的兄弟子窗口会互相裁剪 ——
    /// 日历矩形覆盖到的地方下层不绘制。移走后那块区域必须由下层自己收到失效通知才会补画；
    /// 顶层窗口有 DWM 兜底，跨进程 DirectComposition 子窗口没有。这里只失效暴露出来的细条，
    /// 宿主连同下层兄弟窗口只重画那几条，既不整屏刷新，也不触碰自己的矩形。</para>
    /// </summary>
    /// <param name="oldScreenRect">移动 / 缩放前的窗口屏幕矩形（物理像素）。</param>
    public static void RepaintExposedArea(IntPtr hwnd, IntRect oldScreenRect)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var host = GetParent(hwnd);
        if (host == IntPtr.Zero || !IsDesktopHost(host) || !GetWindowRect(hwnd, out var current))
        {
            return;
        }

        var exposed = WindowExposureResolver.ExposedBy(
            oldScreenRect,
            new IntRect(current.Left, current.Top, current.Right, current.Bottom));
        RepaintHostRegions(host, exposed);
    }

    /// <summary>
    /// 桌面层加固：窗口隐藏（收进托盘）或即将销毁时，把当前覆盖的整块区域通知宿主重画，
    /// 让下层图标层把被盖住的部分补回来。
    /// </summary>
    public static void RepaintAreaUnderWindow(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }

        var host = GetParent(hwnd);
        if (host == IntPtr.Zero || !IsDesktopHost(host) || !GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        RepaintHostRegions(host, new[] { new IntRect(rect.Left, rect.Top, rect.Right, rect.Bottom) });
    }

    /// <summary>
    /// 把屏幕坐标矩形换算成宿主客户区坐标、裁到客户区内，再让宿主连同下层兄弟窗口失效重画。
    /// </summary>
    private static void RepaintHostRegions(IntPtr host, IReadOnlyList<IntRect> screenRects)
    {
        if (screenRects.Count == 0 || !GetClientRect(host, out var client))
        {
            return;
        }

        foreach (var screen in screenRects)
        {
            var topLeft = new Point32 { X = screen.Left, Y = screen.Top };
            var bottomRight = new Point32 { X = screen.Right, Y = screen.Bottom };
            if (!ScreenToClient(host, ref topLeft) || !ScreenToClient(host, ref bottomRight))
            {
                continue;
            }

            var update = new Rect32
            {
                Left = Math.Max(topLeft.X, 0),
                Top = Math.Max(topLeft.Y, 0),
                Right = Math.Min(bottomRight.X, client.Right),
                Bottom = Math.Min(bottomRight.Y, client.Bottom)
            };
            if (update.Right <= update.Left || update.Bottom <= update.Top)
            {
                continue;
            }

            // 只失效这一条区域：宿主 + 与它相交的子孙窗口（桌面图标层 / 桌面整理程序等）。
            // 刻意不加 RDW_UPDATENOW：同步等别的进程（explorer / 桌面整理软件）重绘会把拖动拖卡，
            // 交给它们自己的消息循环尽快处理即可。
            RedrawWindow(host, ref update, IntPtr.Zero, RdwInvalidate | RdwAllChildren);
        }
    }

    /// <summary>这个窗口现在是不是挂在桌面宿主下面。</summary>
    public static bool IsAttached(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return false;
        }

        var parent = GetParent(hwnd);
        return parent != IntPtr.Zero && IsWindow(parent) && (parent == _host || IsDesktopHost(parent));
    }

    /// <summary>取窗口当前的屏幕坐标（物理像素）。</summary>
    public static PixelPoint CurrentScreenPosition(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect))
        {
            return new PixelPoint(rect.Left, rect.Top);
        }

        return new PixelPoint(0, 0);
    }

    /// <summary>
    /// 切换 <c>WS_EX_NOACTIVATE</c>。静息态置位，点击不抢前台；输入框获得焦点时清零，
    /// 让键盘消息能送进来。两种状态都不会改变顶层宿主的 Z 序。
    /// </summary>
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
        var desired = style | WsExToolWindow;
        if (desired != style)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(desired));
        }
    }

    /// <summary>
    /// 给桌面层里的输入框让出键盘，但<b>不</b>抬升窗口、<b>不</b>抢前台。
    /// 通过临时AttachThreadInput + SetFocus 把输入焦点交给子窗口；
    /// 顶层仍是 explorer 的 Progman/WorkerW，它始终垫在普通窗口之下。
    /// </summary>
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
            // 输入焦点拿不到不致命：至少 WS_EX_NOACTIVATE 已经摘掉，Avalonia 自己的 Focus() 还能兜底。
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

    private static bool IsDesktopHost(IntPtr hwnd) =>
        ClassIs(hwnd, WorkerWClass) || ClassIs(hwnd, ProgmanClass);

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
    private const long WsExNoActivate = 0x08000000;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint RdwInvalidate = 0x0001;
    private const uint RdwAllChildren = 0x0080;
    private const uint SmtoNormal = 0x0000;
    private const int ClassNameCapacity = 64;

    private const string ProgmanClass = "Progman";
    private const string WorkerWClass = "WorkerW";
    private const string DefViewClass = "SHELLDLL_DefView";

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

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
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref Point32 point);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, ref Rect32 lprcUpdate, IntPtr hrgnUpdate, uint flags);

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
