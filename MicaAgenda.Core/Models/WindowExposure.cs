namespace MicaAgenda.App.Models;

/// <summary>物理像素矩形（屏幕坐标）。</summary>
public readonly record struct IntRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool IsEmpty => Right <= Left || Bottom <= Top;
}

/// <summary>
/// 桌面层加固用：算出窗口移动 / 缩放后「原来盖住、现在不再盖住」的区域。
///
/// <para><b>为什么需要它。</b>日历是桌面宿主（WorkerW）的 WS_CHILD 子窗口，和桌面图标层
/// （SHELLDLL_DefView，以及酷呆桌面这类接管图标层的第三方窗口）互为兄弟。Win32 的兄弟子窗口
/// 会互相裁剪：日历矩形覆盖到的地方，下面的图标层不绘制；移走后那块区域要靠下层自己重绘才能
/// 恢复。普通顶层窗口移动时由 DWM 负责失效，但跨进程子窗口 + DirectComposition 的组合下，
/// 下层（explorer / 桌面整理软件）不一定收到失效通知，于是边界处可能留下没重绘的残片。
/// 这里精确算出需要补画的区域（旧矩形 − 新矩形，互不重叠的最多 4 块竖/横条），
/// 交给 <c>DesktopLayer</c> 用 <c>RedrawWindow(..., RDW_INVALIDATE | RDW_ALLCHILDREN)</c>
/// 让宿主连同下层兄弟窗口只重画这几条，不整屏刷新、也不碰自己的区域。</para>
/// </summary>
public static class WindowExposureResolver
{
    /// <summary>
    /// 旧矩形里不再被新矩形覆盖的部分。<paramref name="after"/> 传 null 表示窗口被隐藏
    /// 或摘离桌面层（整块旧区域都暴露出来）。
    ///
    /// <para>返回的矩形两两不相交、完整覆盖 <c>before − after</c>；没有暴露面积时返回空列表。</para>
    /// </summary>
    public static IReadOnlyList<IntRect> ExposedBy(IntRect before, IntRect? after)
    {
        if (before.IsEmpty)
        {
            return Array.Empty<IntRect>();
        }

        if (after is not { } next || next.IsEmpty)
        {
            return new[] { before };
        }

        // 计算交集；完全不相交时旧矩形整块都暴露。
        var overlapLeft = Math.Max(before.Left, next.Left);
        var overlapTop = Math.Max(before.Top, next.Top);
        var overlapRight = Math.Min(before.Right, next.Right);
        var overlapBottom = Math.Min(before.Bottom, next.Bottom);
        if (overlapRight <= overlapLeft || overlapBottom <= overlapTop)
        {
            return new[] { before };
        }

        var result = new List<IntRect>(4);

        // 左侧整条（贯穿旧矩形高度）
        if (before.Left < overlapLeft)
        {
            result.Add(new IntRect(before.Left, before.Top, overlapLeft, before.Bottom));
        }

        // 右侧整条
        if (overlapRight < before.Right)
        {
            result.Add(new IntRect(overlapRight, before.Top, before.Right, before.Bottom));
        }

        // 中间列里，旧矩形高于新矩形的上沿 / 低于新矩形的下沿
        if (before.Top < overlapTop)
        {
            result.Add(new IntRect(overlapLeft, before.Top, overlapRight, overlapTop));
        }

        if (overlapBottom < before.Bottom)
        {
            result.Add(new IntRect(overlapLeft, overlapBottom, overlapRight, before.Bottom));
        }

        return result;
    }
}
