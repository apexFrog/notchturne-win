using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NotchturneWin.Models;

public enum LyricsPlacement
{
    Notch,
    Floating,
    NotchAndFloating,
    Hidden
}

public enum LyricsMode
{
    Classic,
    Karaoke,
    Bounce,
    Typing,
    SingleLine
}

public enum FloatingPosition
{
    BottomCenter,
    TopBelowNotch,
    Custom
}

public enum MiniLyricsStyle
{
    BelowTitle,
    ReplaceTitle
}

public enum NotchBackgroundMode
{
    Black,
    Glass,
    CoverGlass,
    CoverBlack
}

public enum VisualizerStyle
{
    Bars,
    Dashes,
    Wave,
    Blocks,
    None
}

public enum NotchDockEdge
{
    Top,
    Bottom,
    Left,
    Right,
    Floating,
    CornerTopLeft,
    CornerTopRight,
    CornerBottomLeft,
    CornerBottomRight
}

public enum SideProgressStyle
{
    Ring,
    Bar,
    Dots,
    Time,
    Capsule
}

public enum CoverShimmerStyle
{
    Aurora,
    SpotifyMesh
}

public enum NotchStyle
{
    Notch,
    DynamicPill,
    MacNotch,
    Compact,
    Glow
}

public enum CalendarStyle
{
    Classic,
    Card,
    WeekStrip,
    Minimal
}

public enum BottomVisualizerMode
{
    Off,
    Bars,
    Wave
}

public class AppSettings
{
    public bool ShowLyrics { get; set; } = true;
    public LyricsPlacement LyricsPlacement { get; set; } = LyricsPlacement.Notch;
    public LyricsMode LyricsMode { get; set; } = LyricsMode.Karaoke;
    public bool LockActiveLine { get; set; } = true;
    public bool ShowLyricsInMiniNotch { get; set; } = false;
    public MiniLyricsStyle MiniLyricsStyle { get; set; } = MiniLyricsStyle.BelowTitle;
    public double LyricsOffsetSeconds { get; set; } = 0.2;

    public NotchStyle NotchStyle { get; set; } = NotchStyle.Notch;
    public NotchBackgroundMode NotchBackground { get; set; } = NotchBackgroundMode.Black;
    public bool CoverShimmerEnabled { get; set; } = true;
    public CoverShimmerStyle CoverShimmerStyle { get; set; } = CoverShimmerStyle.Aurora;
    public bool LiveBackground { get; set; } = true;
    public double BackgroundReactivity { get; set; } = 0.65;
    public double BackgroundBlur { get; set; } = 5.0;

    public VisualizerStyle VisualizerStyle { get; set; } = VisualizerStyle.Bars;
    public bool AudioReactiveVisualizer { get; set; } = true;
    public BottomVisualizerMode BottomVisualizerMode { get; set; } = BottomVisualizerMode.Bars;
    public double VisualizerSensitivity { get; set; } = 1.2;

    public bool WavyProgressBar { get; set; } = true;

    public bool ShowClock { get; set; } = true;
    public bool ShowClockSeconds { get; set; } = false;
    public bool ShowMiniDate { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    public CalendarStyle CalendarStyle { get; set; } = CalendarStyle.Classic;

    public NotchDockEdge DockEdge { get; set; } = NotchDockEdge.Top;
    public double? NotchCustomX { get; set; }
    public double? NotchCustomY { get; set; }
    public bool AllowNotchDrag { get; set; } = true;
    public bool SideEdgeAutoExpand { get; set; } = true;
    public SideProgressStyle SideProgressStyle { get; set; } = SideProgressStyle.Ring;
    public bool SideProgressBottomToTop { get; set; } = true;
    public bool CornerWrapBetaEnabled { get; set; } = false;

    public bool UseAppleMusicHdCover { get; set; } = true;
    public bool IgnoreBrowsers { get; set; } = true;
    public List<string> BlockedApps { get; set; } = new();

    public bool ShowCalendar { get; set; } = true;
    public bool ShowClipboard { get; set; } = true;
    public int ClipboardMaxEntries { get; set; } = 5;
    public string Language { get; set; } = "ru";

    public FloatingPosition FloatingPosition { get; set; } = FloatingPosition.BottomCenter;
    public double? FloatingCustomLeft { get; set; }
    public double? FloatingCustomTop { get; set; }
    public double FloatingFontSize { get; set; } = 22;
    public double FloatingOpacity { get; set; } = 0.92;
    public bool FloatingClickThrough { get; set; } = true;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NotchturneWin",
        "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.BlockedApps ??= new();
                    return loaded;
                }
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { }
    }
}
