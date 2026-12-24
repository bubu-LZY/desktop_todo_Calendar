namespace MicaAgenda.App.Models;

/// <summary>
/// 视图模式。历史枚举值保留仅为兼容旧配置反序列化，程序只支持 <see cref="Month"/>。
/// </summary>
public enum CalendarViewMode
{
    Year,
    Month,
    Week,

    /// <summary>纯任务列表视图：不显示日历格子，整个主区只留「今日 + 本周」任务面板。</summary>
    Tasks
}

/// <summary>
/// 主题模式。前 15 个是历史主题（老配置里可能出现，加载时统一迁移到 Notes 六套主题之一）；
/// 末 6 个与捉羊便签 <c>NoteTheme</c> 一一对应，是现役可选主题的唯一集合。
/// </summary>
public enum CalendarBackgroundMode
{
    // ===== 历史枚举值（禁止删除、禁止位移，否则老 JSON 反序列化会失败）=====
    Glass,
    Transparent,
    Solid,
    None,
    ClearBorder,
    FrostedWhite,
    FrostedGray,
    FrostedDark,
    AcrylicBlue,
    AcrylicMint,
    PaperLight,
    Graphite,
    AcrylicRose,
    AcrylicViolet,
    Cream,
    Caramel,
    Walnut,
    Terracotta,
    BeigeTexture,

    // ===== 与捉羊便签一致的 6 套主题（ThemeCatalog.All 只暴露这六个）=====
    /// <summary>米黄 #FFFFFCF4</summary>
    Paper,
    /// <summary>纯白 #FFFFFF</summary>
    Snow,
    /// <summary>薄荷 #FFF2FBF6</summary>
    Mint,
    /// <summary>天蓝 #FFF3F8FE</summary>
    Sky,
    /// <summary>樱粉 #FFFDF4F6</summary>
    Blush,
    /// <summary>石墨 #FF262A31（深色）</summary>
    Slate
}

public static class CalendarBackgroundModeExtensions
{
    /// <summary>
    /// 把旧主题迁到与捉羊便签一致的 6 套主题。按色相最接近的原则映射：
    /// 冷蓝→天蓝、绿→薄荷、粉/紫→樱粉、所有深色→石墨、其余浅色按底色暖度→米黄或纯白。
    /// </summary>
    public static CalendarBackgroundMode MigrateLegacy(this CalendarBackgroundMode mode) => mode switch
    {
        CalendarBackgroundMode.Paper
            or CalendarBackgroundMode.Snow
            or CalendarBackgroundMode.Mint
            or CalendarBackgroundMode.Sky
            or CalendarBackgroundMode.Blush
            or CalendarBackgroundMode.Slate => mode,

        CalendarBackgroundMode.AcrylicBlue => CalendarBackgroundMode.Sky,
        CalendarBackgroundMode.AcrylicMint => CalendarBackgroundMode.Mint,
        CalendarBackgroundMode.AcrylicRose
            or CalendarBackgroundMode.AcrylicViolet => CalendarBackgroundMode.Blush,

        CalendarBackgroundMode.FrostedDark
            or CalendarBackgroundMode.Graphite
            or CalendarBackgroundMode.Walnut
            or CalendarBackgroundMode.Terracotta => CalendarBackgroundMode.Slate,

        CalendarBackgroundMode.FrostedWhite => CalendarBackgroundMode.Snow,
        _ => CalendarBackgroundMode.Paper
    };
}

public sealed class CalendarSettings
{
    private CalendarViewMode _viewMode = CalendarViewMode.Month;

    /// <summary>只支持月视图；写入历史视图值一律强制回到月视图。</summary>
    public CalendarViewMode ViewMode
    {
        get => _viewMode;
        set => _viewMode = CalendarViewMode.Month;
    }

    /// <summary>默认米黄（与捉羊便签默认纸色一致）。</summary>
    public CalendarBackgroundMode BackgroundMode
    {
        get => _backgroundMode.MigrateLegacy();
        set => _backgroundMode = value.MigrateLegacy();
    }

    private CalendarBackgroundMode _backgroundMode = CalendarBackgroundMode.Paper;

    /// <summary>纸片不透明度（与便签一致：0.35 ~ 1.0，默认 1.0）。</summary>
    public double Opacity { get; set; } = 1.0;
    public double CellScale { get; set; } = 1.0;
    public double CellHeight { get; set; } = 74;
    /// <summary>周视图日期格子的高度（历史字段，仅为兼容旧配置保留）。</summary>
    public double WeekCellHeight { get; set; } = 122;

    /// <summary>置顶开关（历史字段，只支持真正桌面层，恒为 false）。</summary>
    public bool AlwaysOnTop
    {
        get => false;
        set { }
    }

    public bool AutoStart { get; set; }
    public bool HighPriorityStartup { get; set; }
    public WindowBounds WindowBounds { get; set; } = new(120, 90, 980, 680);
    public WindowBounds? MonthWindowBounds { get; set; }
    public WindowBounds? WeekWindowBounds { get; set; }
    public WindowBounds? YearWindowBounds { get; set; }
}
