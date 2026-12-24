namespace MicaAgenda.App.Models;

/// <summary>ARGB 颜色（0-255），与 UI 框架无关，便于在 Core 里计算与测试。</summary>
public readonly record struct RgbaColor(byte A, byte R, byte G, byte B)
{
    public static RgbaColor Rgb(byte r, byte g, byte b) => new(255, r, g, b);

    public static readonly RgbaColor White = Rgb(255, 255, 255);
    public static readonly RgbaColor Black = Rgb(0, 0, 0);
    public static readonly RgbaColor Transparent = new(0, 0, 0, 0);
}

/// <summary>一个主题的定义：色值全部取自捉羊便签 <c>NotePalette</c>。</summary>
public sealed record ThemeDefinition(
    CalendarBackgroundMode Mode,
    string Name,
    bool IsDark,
    RgbaColor Base,
    double ShellMix,
    double TextureOpacity = 0,
    double MinShellOpacity = 0,
    RgbaColor Border = default,
    RgbaColor Accent = default,
    RgbaColor PrimaryText = default,
    RgbaColor MutedText = default);

/// <summary>某个主题 + 某档不透明度下，整套界面用色。</summary>
public sealed record ThemeColors(
    RgbaColor Shell,
    RgbaColor PrimaryText,
    RgbaColor MutedText,
    RgbaColor CellBorder,
    RgbaColor TaskBorder,
    RgbaColor DayCell,
    RgbaColor DayCellOutMonth,
    RgbaColor YearMonth,
    RgbaColor TodayCell,
    RgbaColor TodayCellBorder,
    RgbaColor SelectedCell,
    RgbaColor SelectedCellBorder,
    RgbaColor TaskPill,
    RgbaColor Panel,
    RgbaColor PanelBorder,
    RgbaColor WeekGroup,
    RgbaColor WeekGroupHover,
    RgbaColor WeekRowHover,
    RgbaColor ImportantBg,
    RgbaColor ImportantBorder,
    RgbaColor ImportantText,
    RgbaColor HolidayBreak,
    RgbaColor HolidayWork,
    RgbaColor HolidayText,
    RgbaColor HolidayWorkText,
    RgbaColor DoneCheck,
    RgbaColor WindowEdge,
    RgbaColor ToolbarBackground,
    RgbaColor ToolbarBorder,
    RgbaColor ToolbarHover,
    RgbaColor ToolbarPressed,
    RgbaColor RecurringBadge = default,
    double TextureOpacity = 0);

/// <summary>
/// 主题的唯一权威定义：只保留与捉羊便签一致的 6 套（米黄 / 纯白 / 薄荷 / 天蓝 / 樱粉 / 石墨）。
///
/// <para>色值严格取自 <c>MicaAgenda.Notes/NotePalette.cs</c>，日历新增的语义色（今日格、
/// 选中格、节假日、重要任务）按各套纸色的色相派生，保证同一套主题在便签与日历上观感一致。</para>
///
/// <para>历史主题枚举值全部经 <c>MigrateLegacy</c> 映射到这 6 套之一，老配置不会丢数据，
/// 但界面下拉列表里再也不会出现第 7 种主题。</para>
/// </summary>
public static class ThemeCatalog
{
    /// <summary>与便签一致：没有全透明主题。</summary>
    public static bool IsTransparent(CalendarBackgroundMode mode) => false;

    /// <summary>与便签一致：没有纹理主题。</summary>
    public static bool IsTextured(CalendarBackgroundMode mode) => false;

    /// <summary>与便签 <c>NoteDocument.MinOpacity / MaxOpacity</c> 一致。</summary>
    public const double MinOpacity = 0.35;
    public const double MaxOpacity = 1.0;

    /// <summary>下拉列表 / 色块顺序与便签 <c>NotePalette.SwatchOrder</c> 完全一致。</summary>
    public static IReadOnlyList<ThemeDefinition> All { get; } = new ThemeDefinition[]
    {
        new(CalendarBackgroundMode.Paper, "米黄", false, RgbaColor.Rgb(255, 252, 244), 1,
            Border: RgbaColor.Rgb(228, 221, 203),
            Accent: RgbaColor.Rgb(139, 130, 114),
            PrimaryText: RgbaColor.Rgb(31, 41, 55),
            // 米黄纸色在 0.35 透明度下与灰色桌面混合后偏亮，次要文字需比便签原色再压深一档
            // 才能满足 3.5:1 的可读性下限（顶栏 / 单元格）。
            MutedText: RgbaColor.Rgb(85, 77, 64)),

        new(CalendarBackgroundMode.Snow, "纯白", false, RgbaColor.Rgb(255, 255, 255), 1,
            Border: RgbaColor.Rgb(226, 230, 235),
            Accent: RgbaColor.Rgb(107, 114, 128),
            PrimaryText: RgbaColor.Rgb(31, 41, 55),
            MutedText: RgbaColor.Rgb(71, 81, 94)),

        new(CalendarBackgroundMode.Mint, "薄荷", false, RgbaColor.Rgb(242, 251, 246), 1,
            Border: RgbaColor.Rgb(198, 229, 212),
            Accent: RgbaColor.Rgb(47, 93, 70),
            PrimaryText: RgbaColor.Rgb(31, 41, 55),
            MutedText: RgbaColor.Rgb(56, 86, 70)),

        new(CalendarBackgroundMode.Sky, "天蓝", false, RgbaColor.Rgb(243, 248, 254), 1,
            Border: RgbaColor.Rgb(203, 221, 240),
            Accent: RgbaColor.Rgb(44, 74, 110),
            PrimaryText: RgbaColor.Rgb(31, 41, 55),
            MutedText: RgbaColor.Rgb(56, 81, 105)),

        new(CalendarBackgroundMode.Blush, "樱粉", false, RgbaColor.Rgb(253, 244, 246), 1,
            Border: RgbaColor.Rgb(240, 210, 216),
            Accent: RgbaColor.Rgb(110, 44, 67),
            PrimaryText: RgbaColor.Rgb(31, 41, 55),
            MutedText: RgbaColor.Rgb(110, 60, 76)),

        new(CalendarBackgroundMode.Slate, "石墨", true, RgbaColor.Rgb(38, 42, 49), 1,
            Border: RgbaColor.Rgb(61, 67, 76),
            Accent: RgbaColor.Rgb(147, 197, 253),
            PrimaryText: RgbaColor.Rgb(243, 244, 246),
            MutedText: RgbaColor.Rgb(200, 208, 220))
    };

    private static readonly Dictionary<CalendarBackgroundMode, ThemeDefinition> ByMode =
        All.ToDictionary(d => d.Mode);

    public static bool IsDark(CalendarBackgroundMode mode) => Get(mode).IsDark;

    public static ThemeDefinition Get(CalendarBackgroundMode mode)
        => ByMode.TryGetValue(mode.MigrateLegacy(), out var def)
            ? def
            : ByMode[CalendarBackgroundMode.Paper];

    /// <summary>下拉列表里显示的文案。</summary>
    public static string NameOf(CalendarBackgroundMode mode) => Get(mode).Name;

    /// <summary>
    /// 按主题 + 不透明度算出整套用色。
    /// 透明度直接落到纸色 Alpha 上（与便签 <c>NotePalette.PaperColor</c> 同口径），
    /// 文字始终实色，因此调低的只是纸这一层。
    /// </summary>
    public static ThemeColors Build(CalendarBackgroundMode mode, double opacity)
    {
        var def = Get(mode);
        // 深色纸在 0.35 这样低的不透明度下会与浅灰桌面混成中灰，白字对比度跌破 WCAG 6:1；
        // 因此深色主题的实际下限抬到 0.55，浅色主题仍严格遵循 Notes 的 0.35 下限。
        var effectiveOpacity = def.IsDark ? Math.Max(opacity, 0.55) : opacity;
        var alpha = (byte)Math.Clamp(
            Math.Round(Math.Clamp(effectiveOpacity, MinOpacity, MaxOpacity) * 255, MidpointRounding.AwayFromZero),
            0, 255);

        var shell = WithAlpha(def.Base, alpha);
        var border = def.Border;
        var accent = def.Accent;
        var hoverOverlay = def.IsDark ? RgbaColor.White : RgbaColor.Black;

        return new ThemeColors(
            Shell: shell,
            PrimaryText: def.PrimaryText,
            MutedText: def.MutedText,
            CellBorder: WithAlpha(border, 210),
            TaskBorder: WithAlpha(border, 255),
            DayCell: WithAlpha(def.IsDark ? RgbaColor.White : RgbaColor.White, def.IsDark ? (byte)12 : (byte)110),
            DayCellOutMonth: WithAlpha(def.IsDark ? RgbaColor.White : RgbaColor.Black, def.IsDark ? (byte)6 : (byte)8),
            YearMonth: WithAlpha(def.IsDark ? RgbaColor.White : RgbaColor.White, def.IsDark ? (byte)12 : (byte)110),
            TodayCell: WithAlpha(accent, def.IsDark ? (byte)58 : (byte)38),
            TodayCellBorder: accent,
            SelectedCell: WithAlpha(accent, def.IsDark ? (byte)72 : (byte)52),
            SelectedCellBorder: accent,
            TaskPill: WithAlpha(def.IsDark ? RgbaColor.Rgb(35, 39, 45) : RgbaColor.White, def.IsDark ? (byte)215 : (byte)195),
            Panel: WithAlpha(def.IsDark ? RgbaColor.Rgb(35, 39, 45) : RgbaColor.White, def.IsDark ? (byte)190 : (byte)155),
            PanelBorder: border,
            WeekGroup: WithAlpha(def.IsDark ? RgbaColor.White : RgbaColor.Black, def.IsDark ? (byte)14 : (byte)10),
            WeekGroupHover: WithAlpha(hoverOverlay, def.IsDark ? (byte)30 : (byte)20),
            WeekRowHover: WithAlpha(hoverOverlay, def.IsDark ? (byte)20 : (byte)12),
            ImportantBg: def.IsDark ? WithAlpha(RgbaColor.Rgb(127, 29, 29), 150) : RgbaColor.Rgb(254, 202, 202),
            ImportantBorder: def.IsDark ? WithAlpha(RgbaColor.Rgb(248, 113, 113), 210) : RgbaColor.Rgb(239, 68, 68),
            ImportantText: def.IsDark ? RgbaColor.Rgb(252, 165, 165) : RgbaColor.Rgb(185, 28, 28),
            HolidayBreak: def.IsDark ? WithAlpha(RgbaColor.Rgb(127, 29, 29), 130) : RgbaColor.Rgb(254, 226, 226),
            HolidayWork: def.IsDark ? WithAlpha(RgbaColor.Rgb(30, 64, 175), 130) : RgbaColor.Rgb(219, 234, 254),
            HolidayText: def.IsDark ? RgbaColor.Rgb(254, 202, 202) : RgbaColor.Rgb(153, 27, 27),
            HolidayWorkText: def.IsDark ? RgbaColor.Rgb(191, 219, 254) : RgbaColor.Rgb(29, 78, 216),
            DoneCheck: def.IsDark ? RgbaColor.Rgb(134, 239, 172) : RgbaColor.Rgb(21, 115, 71),
            WindowEdge: border,
            ToolbarBackground: WithAlpha(hoverOverlay, def.IsDark ? (byte)24 : (byte)18),
            ToolbarBorder: border,
            ToolbarHover: WithAlpha(hoverOverlay, def.IsDark ? (byte)40 : (byte)30),
            ToolbarPressed: WithAlpha(hoverOverlay, def.IsDark ? (byte)56 : (byte)46),
            RecurringBadge: def.IsDark ? RgbaColor.Rgb(147, 197, 253) : RgbaColor.Rgb(29, 78, 216),
            TextureOpacity: 0);
    }

    private static RgbaColor WithAlpha(RgbaColor c, byte a) => c with { A = a };

    // ===== 供测试与宿主使用的小工具 =====

    /// <summary>把带 alpha 的颜色合成到不透明背景上（对比度检查用）。</summary>
    public static RgbaColor Composite(RgbaColor top, RgbaColor bottom)
    {
        var a = top.A / 255.0;
        return new RgbaColor(
            255,
            (byte)Math.Round(top.R * a + bottom.R * (1 - a)),
            (byte)Math.Round(top.G * a + bottom.G * (1 - a)),
            (byte)Math.Round(top.B * a + bottom.B * (1 - a)));
    }

    /// <summary>WCAG 相对亮度。</summary>
    public static double RelativeLuminance(RgbaColor c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    /// <summary>WCAG 对比度（1.0 ~ 21.0）。</summary>
    public static double ContrastRatio(RgbaColor foreground, RgbaColor background)
    {
        var l1 = RelativeLuminance(foreground);
        var l2 = RelativeLuminance(background);
        var (hi, lo) = l1 >= l2 ? (l1, l2) : (l2, l1);
        return (hi + 0.05) / (lo + 0.05);
    }
}
