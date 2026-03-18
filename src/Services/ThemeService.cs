using Avalonia;
using Avalonia.Media;

namespace CoastalCommandCenter.Services;

/// <summary>
/// Switches the application between the default dark theme and the Nord theme
/// by mutating the Color property of shared SolidColorBrush resources.
/// </summary>
public static class ThemeService
{
    public static bool IsNord { get; private set; }

    // ── Default palette ──────────────────────────────────────────────────────
    private static readonly Dictionary<string, Color> DefaultColors = new()
    {
        // Backgrounds
        ["BrushBackgroundBase"]       = Color.Parse("#000000"),
        ["BrushBackgroundChrome"]     = Color.Parse("#0a0a0a"),
        ["BrushBackgroundElevated"]   = Color.Parse("#050505"),
        ["BrushCardBackground"]       = Color.Parse("#070707"),
        ["BrushGroupHeaderBackground"]= Color.Parse("#0d1117"),
        ["BrushGroupHeaderHover"]     = Color.Parse("#161B22"),
        ["BrushGroupHeaderPressed"]   = Color.Parse("#1c2330"),

        // Border hierarchy
        ["BrushBorderSubtle"]       = Color.Parse("#1a1a1a"),
        ["BrushBorderMedium"]       = Color.Parse("#1e2d4a"),
        ["BrushMenuBarBackground"]  = Color.Parse("#0d1117"),
        ["BrushSplitterLine"]       = Color.Parse("#1a2744"),

        // Accent
        ["BrushAccentPrimary"]   = Color.Parse("#4a90e2"),
        ["BrushAccentSecondary"] = Color.Parse("#2a5298"),
        ["BrushAccentBright"]    = Color.Parse("#7fb3ff"),

        // Danger
        ["BrushDangerPrimary"]   = Color.Parse("#ff4444"),
        ["BrushDangerSecondary"] = Color.Parse("#d32f2f"),
        ["BrushDangerMuted"]     = Color.Parse("#ff6666"),

        // Text
        ["BrushTextWhite"]       = Color.Parse("#ffffff"),
        ["BrushTextSubtle"]      = Color.Parse("#d6d6d6"),
        ["BrushTextInput"]       = Color.Parse("#d9e7fb"),
        ["BrushTextInputBright"] = Color.Parse("#dce9fb"),

        // Interactive buttons
        ["BrushCmdButtonBackground"]      = Color.Parse("#0a1628"),
        ["BrushCmdButtonHover"]           = Color.Parse("#1a2744"),
        ["BrushLiveButtonBackground"]     = Color.Parse("#1a0a0a"),
        ["BrushLiveButtonHover"]          = Color.Parse("#3b1111"),
        ["BrushCloseButtonHover"]         = Color.Parse("#2b1010"),
        ["BrushSelectedCardBackground"]   = Color.Parse("#122238"),
        ["BrushLiveFeedOptionBackground"] = Color.Parse("#0c1420"),

        // Feed selector row
        ["BrushFeedRowBackground"]    = Color.Parse("#0A111C"),
        ["BrushFeedRowBorder"]        = Color.Parse("#2B3E53"),
        ["BrushFeedRowHover"]         = Color.Parse("#132033"),
        ["BrushFeedRowBorderHover"]   = Color.Parse("#456585"),
        ["BrushFeedRowChecked"]       = Color.Parse("#17304A"),
        ["BrushFeedRowPressed"]       = Color.Parse("#1C3A58"),

        // Feed selector checkbox
        ["BrushFeedCheckBackground"]        = Color.Parse("#0E1621"),
        ["BrushFeedCheckBorder"]            = Color.Parse("#8FA3B7"),
        ["BrushFeedCheckBorderHover"]       = Color.Parse("#B9CBDD"),
        ["BrushFeedCheckBackgroundPressed"] = Color.Parse("#111D2C"),
        ["BrushFeedCheckBorderPressed"]     = Color.Parse("#A1B5C9"),
        ["BrushFeedCheckBackgroundChecked"] = Color.Parse("#245E93"),
        ["BrushFeedCheckBorderChecked"]     = Color.Parse("#8CC0ED"),
        ["BrushFeedCheckStroke"]            = Color.Parse("#EAF2FB"),

        // Feed selector pill
        ["BrushFeedPillBackground"]        = Color.Parse("#0f1d31"),
        ["BrushFeedPillBorder"]            = Color.Parse("#335577"),
        ["BrushFeedPillText"]              = Color.Parse("#9abde5"),
        ["BrushFeedPillBackgroundChecked"] = Color.Parse("#21466f"),
        ["BrushFeedPillBorderChecked"]     = Color.Parse("#6ba6e8"),
        ["BrushFeedPillTextChecked"]       = Color.Parse("#e7f2ff"),
    };

    // ── Nord palette ─────────────────────────────────────────────────────────
    private static readonly Dictionary<string, Color> NordColors = new()
    {
        // Polar Night backgrounds
        ["BrushBackgroundBase"]       = Color.Parse("#2E3440"),
        ["BrushBackgroundChrome"]     = Color.Parse("#3B4252"),
        ["BrushBackgroundElevated"]   = Color.Parse("#2E3440"),
        ["BrushCardBackground"]       = Color.Parse("#3B4252"),
        ["BrushGroupHeaderBackground"]= Color.Parse("#434C5E"),
        ["BrushGroupHeaderHover"]     = Color.Parse("#4C566A"),
        ["BrushGroupHeaderPressed"]   = Color.Parse("#4C566A"),

        // Border hierarchy
        ["BrushBorderSubtle"]       = Color.Parse("#434C5E"),
        ["BrushBorderMedium"]       = Color.Parse("#4C566A"),
        ["BrushMenuBarBackground"]  = Color.Parse("#3B4252"),
        ["BrushSplitterLine"]       = Color.Parse("#4C566A"),

        // Frost accents
        ["BrushAccentPrimary"]   = Color.Parse("#81A1C1"),
        ["BrushAccentSecondary"] = Color.Parse("#5E81AC"),
        ["BrushAccentBright"]    = Color.Parse("#88C0D0"),

        // Aurora danger
        ["BrushDangerPrimary"]   = Color.Parse("#BF616A"),
        ["BrushDangerSecondary"] = Color.Parse("#BF616A"),
        ["BrushDangerMuted"]     = Color.Parse("#BF616A"),

        // Snow Storm text
        ["BrushTextWhite"]       = Color.Parse("#ECEFF4"),
        ["BrushTextSubtle"]      = Color.Parse("#D8DEE9"),
        ["BrushTextInput"]       = Color.Parse("#E5E9F0"),
        ["BrushTextInputBright"] = Color.Parse("#E5E9F0"),

        // Interactive buttons
        ["BrushCmdButtonBackground"]      = Color.Parse("#3B4252"),
        ["BrushCmdButtonHover"]           = Color.Parse("#434C5E"),
        ["BrushLiveButtonBackground"]     = Color.Parse("#3B4252"),
        ["BrushLiveButtonHover"]          = Color.Parse("#434C5E"),
        ["BrushCloseButtonHover"]         = Color.Parse("#434C5E"),
        ["BrushSelectedCardBackground"]   = Color.Parse("#434C5E"),
        ["BrushLiveFeedOptionBackground"] = Color.Parse("#3B4252"),

        // Feed selector row
        ["BrushFeedRowBackground"]    = Color.Parse("#3B4252"),
        ["BrushFeedRowBorder"]        = Color.Parse("#4C566A"),
        ["BrushFeedRowHover"]         = Color.Parse("#434C5E"),
        ["BrushFeedRowBorderHover"]   = Color.Parse("#81A1C1"),
        ["BrushFeedRowChecked"]       = Color.Parse("#434C5E"),
        ["BrushFeedRowPressed"]       = Color.Parse("#4C566A"),

        // Feed selector checkbox
        ["BrushFeedCheckBackground"]        = Color.Parse("#3B4252"),
        ["BrushFeedCheckBorder"]            = Color.Parse("#81A1C1"),
        ["BrushFeedCheckBorderHover"]       = Color.Parse("#88C0D0"),
        ["BrushFeedCheckBackgroundPressed"] = Color.Parse("#434C5E"),
        ["BrushFeedCheckBorderPressed"]     = Color.Parse("#81A1C1"),
        ["BrushFeedCheckBackgroundChecked"] = Color.Parse("#5E81AC"),
        ["BrushFeedCheckBorderChecked"]     = Color.Parse("#88C0D0"),
        ["BrushFeedCheckStroke"]            = Color.Parse("#ECEFF4"),

        // Feed selector pill
        ["BrushFeedPillBackground"]        = Color.Parse("#3B4252"),
        ["BrushFeedPillBorder"]            = Color.Parse("#5E81AC"),
        ["BrushFeedPillText"]              = Color.Parse("#8FBCBB"),
        ["BrushFeedPillBackgroundChecked"] = Color.Parse("#5E81AC"),
        ["BrushFeedPillBorderChecked"]     = Color.Parse("#88C0D0"),
        ["BrushFeedPillTextChecked"]       = Color.Parse("#ECEFF4"),
    };

    // ── Glow effect colors ───────────────────────────────────────────────────
    private static readonly Color DefaultGlowStrong = Color.Parse("#AA4A90E2");
    private static readonly Color DefaultGlowSoft   = Color.Parse("#8C4A90E2");
    private static readonly Color DefaultGlowRed    = Color.Parse("#99FF4444");

    private static readonly Color NordGlowStrong = Color.Parse("#AA81A1C1");
    private static readonly Color NordGlowSoft   = Color.Parse("#8C5E81AC");
    private static readonly Color NordGlowRed    = Color.Parse("#99BF616A");

    /// <summary>
    /// Applies the Nord theme or restores the default theme.
    /// </summary>
    public static void Apply(bool useNord)
    {
        IsNord = useNord;
        var palette = useNord ? NordColors : DefaultColors;
        var resources = Application.Current!.Resources;

        foreach (var (key, color) in palette)
        {
            if (resources.TryGetResource(key, null, out var res) && res is SolidColorBrush brush)
            {
                brush.Color = color;
            }
        }

        // Update glow effects
        if (resources.TryGetResource("GlowBlueStrong", null, out var gs) && gs is DropShadowEffect glowStrong)
            glowStrong.Color = useNord ? NordGlowStrong : DefaultGlowStrong;

        if (resources.TryGetResource("GlowBlueSoft", null, out var gso) && gso is DropShadowEffect glowSoft)
            glowSoft.Color = useNord ? NordGlowSoft : DefaultGlowSoft;

        if (resources.TryGetResource("GlowRedSoft", null, out var gr) && gr is DropShadowEffect glowRed)
            glowRed.Color = useNord ? NordGlowRed : DefaultGlowRed;
    }
}
