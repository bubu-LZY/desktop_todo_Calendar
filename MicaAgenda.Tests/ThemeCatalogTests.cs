using MicaAgenda.App.Models;

namespace MicaAgenda.Tests;

/// <summary>
/// 主题调色板。重构后只保留与捉羊便签一致的 6 套主题
/// （米黄 / 纯白 / 薄荷 / 天蓝 / 樱粉 / 石墨），色值来自 NotePalette。
/// 历史主题在加载时统一迁移到这 6 套之一，不再出现在可选列表里。
/// </summary>
public sealed class ThemeCatalogTests
{
    private static double Distance(RgbaColor a, RgbaColor b)
    {
        double dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    [Fact]
    public void All_ContainsExactlyTheSixNotesThemes()
    {
        Assert.Equal(6, ThemeCatalog.All.Count);
        Assert.Equal(
            new[]
            {
                CalendarBackgroundMode.Paper,
                CalendarBackgroundMode.Snow,
                CalendarBackgroundMode.Mint,
                CalendarBackgroundMode.Sky,
                CalendarBackgroundMode.Blush,
                CalendarBackgroundMode.Slate
            },
            ThemeCatalog.All.Select(d => d.Mode).ToArray());
        Assert.Equal(
            new[] { "米黄", "纯白", "薄荷", "天蓝", "樱粉", "石墨" },
            ThemeCatalog.All.Select(d => d.Name).ToArray());
    }

    [Fact]
    public void All_MatchesNotesPaletteColors()
    {
        Assert.Equal(RgbaColor.Rgb(255, 252, 244), ThemeCatalog.Get(CalendarBackgroundMode.Paper).Base);
        Assert.Equal(RgbaColor.Rgb(255, 255, 255), ThemeCatalog.Get(CalendarBackgroundMode.Snow).Base);
        Assert.Equal(RgbaColor.Rgb(242, 251, 246), ThemeCatalog.Get(CalendarBackgroundMode.Mint).Base);
        Assert.Equal(RgbaColor.Rgb(243, 248, 254), ThemeCatalog.Get(CalendarBackgroundMode.Sky).Base);
        Assert.Equal(RgbaColor.Rgb(253, 244, 246), ThemeCatalog.Get(CalendarBackgroundMode.Blush).Base);
        Assert.Equal(RgbaColor.Rgb(38, 42, 49), ThemeCatalog.Get(CalendarBackgroundMode.Slate).Base);

        Assert.False(ThemeCatalog.IsDark(CalendarBackgroundMode.Paper));
        Assert.True(ThemeCatalog.IsDark(CalendarBackgroundMode.Slate));
    }

    [Fact]
    public void EveryEnumValue_ResolvesWithoutThrowing()
    {
        foreach (var mode in Enum.GetValues<CalendarBackgroundMode>())
        {
            var def = ThemeCatalog.Get(mode);
            Assert.NotNull(def);
            Assert.Contains(def.Mode, ThemeCatalog.All.Select(d => d.Mode));

            var colors = ThemeCatalog.Build(mode, 0.86);
            Assert.NotNull(colors);
            Assert.Equal(0, colors.TextureOpacity);
        }
    }

    [Fact]
    public void LegacyValues_MapToNotesThemes()
    {
        Assert.Equal(CalendarBackgroundMode.Sky, ThemeCatalog.Get(CalendarBackgroundMode.AcrylicBlue).Mode);
        Assert.Equal(CalendarBackgroundMode.Mint, ThemeCatalog.Get(CalendarBackgroundMode.AcrylicMint).Mode);
        Assert.Equal(CalendarBackgroundMode.Blush, ThemeCatalog.Get(CalendarBackgroundMode.AcrylicRose).Mode);
        Assert.Equal(CalendarBackgroundMode.Blush, ThemeCatalog.Get(CalendarBackgroundMode.AcrylicViolet).Mode);
        Assert.Equal(CalendarBackgroundMode.Slate, ThemeCatalog.Get(CalendarBackgroundMode.FrostedDark).Mode);
        Assert.Equal(CalendarBackgroundMode.Slate, ThemeCatalog.Get(CalendarBackgroundMode.Graphite).Mode);
        Assert.Equal(CalendarBackgroundMode.Slate, ThemeCatalog.Get(CalendarBackgroundMode.Walnut).Mode);
        Assert.Equal(CalendarBackgroundMode.Slate, ThemeCatalog.Get(CalendarBackgroundMode.Terracotta).Mode);
        Assert.Equal(CalendarBackgroundMode.Snow, ThemeCatalog.Get(CalendarBackgroundMode.FrostedWhite).Mode);
        Assert.Equal(CalendarBackgroundMode.Paper, ThemeCatalog.Get(CalendarBackgroundMode.Glass).Mode);
        Assert.Equal(CalendarBackgroundMode.Paper, ThemeCatalog.Get(CalendarBackgroundMode.BeigeTexture).Mode);

        var settings = new CalendarSettings
        {
            BackgroundMode = CalendarBackgroundMode.AcrylicMint
        };
        Assert.Equal(CalendarBackgroundMode.Mint, settings.BackgroundMode);
    }

    [Fact]
    public void NoTransparentOrTexturedThemes()
    {
        foreach (var def in ThemeCatalog.All)
        {
            Assert.False(ThemeCatalog.IsTransparent(def.Mode));
            Assert.False(ThemeCatalog.IsTextured(def.Mode));
            Assert.Equal(0, ThemeCatalog.Build(def.Mode, 1.0).TextureOpacity);
        }
    }

    [Fact]
    public void AllThemes_AreVisuallyDistinct()
    {
        var light = ThemeCatalog.All.Where(d => !d.IsDark).ToList();
        foreach (var group in new[] { light, ThemeCatalog.All.Where(d => d.IsDark).ToList() })
        {
            for (var i = 0; i < group.Count; i++)
            {
                for (var j = i + 1; j < group.Count; j++)
                {
                    var a = ThemeCatalog.Build(group[i].Mode, 1.0).Shell;
                    var b = ThemeCatalog.Build(group[j].Mode, 1.0).Shell;
                    Assert.True(Distance(a, b) >= 8,
                        $"{group[i].Name} 与 {group[j].Name} 的底色几乎重合（Δ={Distance(a, b):F1}）");
                }
            }
        }
    }

    [Fact]
    public void EveryTheme_HasReadableTextOnItsOwnSurfaces()
    {
        var wallpaper = RgbaColor.Rgb(128, 128, 128);

        foreach (var def in ThemeCatalog.All)
        {
            var c = ThemeCatalog.Build(def.Mode, ThemeCatalog.MinOpacity);

            var windowBackground = ThemeCatalog.Composite(c.Shell, wallpaper);
            var cellBackground = ThemeCatalog.Composite(c.DayCell, windowBackground);

            var primary = ThemeCatalog.ContrastRatio(c.PrimaryText, cellBackground);
            var muted = ThemeCatalog.ContrastRatio(c.MutedText, cellBackground);
            var onShell = ThemeCatalog.ContrastRatio(c.MutedText, windowBackground);

            Assert.True(primary >= 6.0, $"{def.Name} 正文对比度只有 {primary:F2}:1");
            Assert.True(muted >= 3.5, $"{def.Name} 次要文字对比度只有 {muted:F2}:1");
            Assert.True(onShell >= 3.5, $"{def.Name} 顶栏次要文字对比度只有 {onShell:F2}:1");
        }
    }

    [Fact]
    public void Opacity_UsesNotesRangeAndReachesFullStrength()
    {
        Assert.Equal(0.35, ThemeCatalog.MinOpacity);
        Assert.Equal(1.0, ThemeCatalog.MaxOpacity);

        foreach (var def in ThemeCatalog.All)
        {
            Assert.Equal(255, ThemeCatalog.Build(def.Mode, 1.0).Shell.A);
            Assert.True(
                ThemeCatalog.Build(def.Mode, 0.35).Shell.A == ThemeCatalog.Build(def.Mode, 0.0).Shell.A,
                $"{def.Name} 应把透明度夹到下限 {ThemeCatalog.MinOpacity}");

            var low = ThemeCatalog.Build(def.Mode, 0.35).Shell.A;
            var mid = ThemeCatalog.Build(def.Mode, 0.65).Shell.A;
            var high = ThemeCatalog.Build(def.Mode, 1.0).Shell.A;
            Assert.True(low < mid && mid < high, $"{def.Name} 的纸色透明度不随滑杆单调变化");
        }
    }

    [Fact]
    public void Composite_And_Contrast_MatchKnownValues()
    {
        Assert.Equal(1.0, ThemeCatalog.ContrastRatio(RgbaColor.White, RgbaColor.White), 3);
        Assert.Equal(21.0, ThemeCatalog.ContrastRatio(RgbaColor.White, RgbaColor.Black), 1);

        var half = new RgbaColor(128, 0, 0, 0);
        var result = ThemeCatalog.Composite(half, RgbaColor.White);
        Assert.InRange(result.R, 126, 130);
    }
}
