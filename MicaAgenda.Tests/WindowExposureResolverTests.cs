using MicaAgenda.App.Models;

namespace MicaAgenda.Tests;

/// <summary>
/// 桌面层加固：窗口移动 / 缩放 / 隐藏后需要让下层（桌面图标层等）重绘的暴露区域。
/// 这一组测试守的是「日历在桌面层移动后，图标层被裁掉的部分能被补画回来」的几何计算。
/// </summary>
public sealed class WindowExposureResolverTests
{
    [Fact]
    public void ExposedBy_NoMovement_ReturnsNothing()
    {
        var rect = new IntRect(100, 100, 300, 300);

        Assert.Empty(WindowExposureResolver.ExposedBy(rect, rect));
    }

    [Fact]
    public void ExposedBy_MoveRightAndDown_ReturnsLeftAndTopStrips()
    {
        var before = new IntRect(100, 100, 300, 300);
        var after = new IntRect(120, 110, 320, 310);

        var exposed = WindowExposureResolver.ExposedBy(before, after);

        Assert.Equal(2, exposed.Count);
        Assert.Contains(new IntRect(100, 100, 120, 300), exposed);  // 左侧整条
        Assert.Contains(new IntRect(120, 100, 300, 110), exposed);  // 上方横条（去掉左侧整条之后的剩余部分）
        Assert.Equal(Area(before) - Area(Intersect(before, after)), Area(exposed));
    }

    [Fact]
    public void ExposedBy_ShrinkInside_ReturnsFourStripsCoveringDifference()
    {
        var before = new IntRect(100, 100, 300, 300);
        var after = new IntRect(120, 130, 280, 270);

        var exposed = WindowExposureResolver.ExposedBy(before, after);

        Assert.Equal(4, exposed.Count);
        Assert.Contains(new IntRect(100, 100, 120, 300), exposed);
        Assert.Contains(new IntRect(280, 100, 300, 300), exposed);
        Assert.Contains(new IntRect(120, 100, 280, 130), exposed);
        Assert.Contains(new IntRect(120, 270, 280, 300), exposed);
        Assert.Equal(Area(before) - Area(after), Area(exposed));
    }

    [Fact]
    public void ExposedBy_MoveDownOnly_ReturnsTopStrip()
    {
        var before = new IntRect(100, 100, 300, 300);
        var after = new IntRect(100, 140, 300, 340);

        var exposed = WindowExposureResolver.ExposedBy(before, after);

        Assert.Equal(new[] { new IntRect(100, 100, 300, 140) }, exposed);
    }

    [Fact]
    public void ExposedBy_PartialOverlap_ReturnsLShapedCoverInDisjointRects()
    {
        var before = new IntRect(100, 100, 300, 300);
        var after = new IntRect(250, 200, 450, 400);

        var exposed = WindowExposureResolver.ExposedBy(before, after);

        // 交集 (250,200)-(300,300)；左条 (100,100)-(250,300)；上条 (250,100)-(300,200)
        Assert.Equal(2, exposed.Count);
        Assert.Contains(new IntRect(100, 100, 250, 300), exposed);
        Assert.Contains(new IntRect(250, 100, 300, 200), exposed);
        Assert.Equal(Area(before) - Area(new IntRect(250, 200, 300, 300)), Area(exposed));
    }

    [Fact]
    public void ExposedBy_NoOverlap_ReturnsWholeOldRect()
    {
        var before = new IntRect(100, 100, 300, 300);
        var after = new IntRect(400, 400, 600, 600);

        Assert.Equal(new[] { before }, WindowExposureResolver.ExposedBy(before, after));
    }

    [Fact]
    public void ExposedBy_HiddenOrDetached_ReturnsWholeOldRect()
    {
        var before = new IntRect(100, 100, 300, 300);

        Assert.Equal(new[] { before }, WindowExposureResolver.ExposedBy(before, null));
    }

    [Fact]
    public void ExposedBy_EmptyBeforeRect_ReturnsNothing()
    {
        Assert.Empty(WindowExposureResolver.ExposedBy(new IntRect(10, 10, 10, 50), new IntRect(0, 0, 100, 100)));
    }

    [Fact]
    public void ExposedBy_RandomMoves_AlwaysDisjointAndCoverExactDifference()
    {
        var rng = new Random(20261225);
        for (var i = 0; i < 200; i++)
        {
            var before = RandomRect(rng);
            var after = RandomRect(rng);

            var exposed = WindowExposureResolver.ExposedBy(before, after);

            // 两两不相交
            for (var a = 0; a < exposed.Count; a++)
            {
                for (var b = a + 1; b < exposed.Count; b++)
                {
                    Assert.True(Intersect(exposed[a], exposed[b]).IsEmpty || Area(Intersect(exposed[a], exposed[b])) == 0);
                }
            }

            // 面积恰好等于旧面积 − 交集面积
            var expectedArea = Area(before) - Area(Intersect(before, after));
            Assert.Equal(expectedArea, Area(exposed));

            // 每个暴露矩形都在旧矩形内，且不与新矩形相交
            foreach (var rect in exposed)
            {
                Assert.True(rect.Left >= before.Left && rect.Top >= before.Top
                            && rect.Right <= before.Right && rect.Bottom <= before.Bottom);
                var overlap = Intersect(rect, after);
                Assert.True(overlap.IsEmpty || Area(overlap) == 0);
            }
        }
    }

    private static IntRect RandomRect(Random rng)
    {
        var left = rng.Next(0, 400);
        var top = rng.Next(0, 400);
        var right = left + rng.Next(20, 300);
        var bottom = top + rng.Next(20, 300);
        return new IntRect(left, top, right, bottom);
    }

    private static IntRect Intersect(IntRect a, IntRect b)
    {
        var l = Math.Max(a.Left, b.Left);
        var t = Math.Max(a.Top, b.Top);
        var r = Math.Min(a.Right, b.Right);
        var btm = Math.Min(a.Bottom, b.Bottom);
        return r > l && btm > t ? new IntRect(l, t, r, btm) : new IntRect(l, t, l, t);
    }

    private static long Area(IntRect r) => r.IsEmpty ? 0 : (long)r.Width * r.Height;

    private static long Area(IEnumerable<IntRect> rects) => rects.Sum(Area);
}
