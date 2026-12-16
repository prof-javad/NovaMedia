using System.Windows;
using System.Windows.Media;
using Lumina.Themes;

namespace Lumina.Settings;

/// <summary>Recolours the accent tokens at runtime. The brushes are unfrozen in Tokens.xaml so every user of them updates.</summary>
public static class Accent
{
    public static double Luminance(Color c)
    {
        static double Ch(byte v) { var s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a); var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R * t + b.R * (1 - t)), (byte)(a.G * t + b.G * (1 - t)), (byte)(a.B * t + b.B * (1 - t)));

    /// <summary>
    /// The accent, its dim tint and the text colour that sits on it, for a chosen swatch.
    /// On a light page a pale accent is darkened until it reads as text (4.6:1) on the page and cards; on dark it is used as chosen.
    /// </summary>
    public static (Color Accent, Color Dim, Color On) For(string hex, bool light)
    {
        var chosen = (Color)ColorConverter.ConvertFromString("#" + hex);
        var pal = light ? Palette.Light : Palette.Dark;
        Color P(string k) => (Color)ColorConverter.ConvertFromString("#" + pal[k]);
        var bg = P("bg");
        if (!light)
        {
            // the shipped default uses the palette's own dim and text colours exactly
            if (string.Equals(hex, Palette.Dark["accent"], StringComparison.OrdinalIgnoreCase)) return (chosen, P("accent-dim"), P("on-accent"));
            var dim = Mix(chosen, bg, 0.26);
            return (chosen, dim, Contrast(Colors.Black, chosen) >= 4.5 ? P("on-accent") : Colors.White);
        }
        if (string.Equals(hex, Palette.Dark["accent"], StringComparison.OrdinalIgnoreCase)) return (P("accent"), P("accent-dim"), P("on-accent"));
        var c = chosen;
        var surfaces = new[] { P("bg"), P("surface"), P("surface-raised") };
        for (var i = 0; i < 30 && surfaces.Any(s => Contrast(c, s) < 4.6); i++) c = Mix(c, Colors.Black, 0.92);
        return (c, Mix(c, Colors.White, 0.18), Contrast(Colors.White, c) >= 4.5 ? Colors.White : Colors.Black);
    }

    /// <summary>
    /// The accent for things that are drawn, not read: corner markers, progress, selection rings. They need 3:1 against the page, not the 4.6:1 text needs,
    /// so a light page keeps a livelier colour than <see cref="For"/> allows. On dark the chosen colour is used as it is.
    /// </summary>
    public static Color Fill(string hex, bool light)
    {
        var chosen = (Color)ColorConverter.ConvertFromString("#" + hex);
        if (!light) return chosen;
        var pal = Palette.Light;
        Color P(string k) => (Color)ColorConverter.ConvertFromString("#" + pal[k]);
        if (string.Equals(hex, Palette.Dark["accent"], StringComparison.OrdinalIgnoreCase)) return P("accent-fill");
        var surfaces = new[] { P("bg"), P("surface"), P("surface-raised") };
        var c = chosen;
        for (var i = 0; i < 30 && surfaces.Any(s => Contrast(c, s) < 3.1); i++) c = Mix(c, Colors.Black, 0.96);
        return c;
    }

    public const string NeonHex = "22D3EE";

    public static LinearGradientBrush MakeNeonGradient()
    {
        Color H(string h) => (Color)ColorConverter.ConvertFromString("#" + h);
        var g = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(H("22D3EE"), 0.0),
                new(H("3B82F6"), 0.35),
                new(H("A855F7"), 0.70),
                new(H("EC4899"), 1.0),
            },
            new Point(0, 0), new Point(1, 1));
        g.Freeze();
        return g;
    }

    public static void Apply(string hex)
    {
        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit) || Application.Current == null) return;
        var (accent, dim, on) = For(hex, ThemeManager.IsLight);
        Set("Accent", accent);
        Set("AccentDim", dim);
        Set("OnAccent", on);
        Set("AccentFill", Fill(hex, ThemeManager.IsLight));
        var r = Application.Current.Resources;
        if (string.Equals(hex, NeonHex, StringComparison.OrdinalIgnoreCase))
        {
            var neonGrad = MakeNeonGradient();
            r["Lumina.Brush.AccentGradient"] = neonGrad;
            r["Lumina.Brush.PlayGradient"] = neonGrad;
            r["Lumina.Brush.AccentBarGradient"] = MakeVertical(neonGrad);
            var white = new SolidColorBrush(Colors.White); white.Freeze();
            r["Lumina.Brush.OnPlay"] = white;
            return;
        }
        r["Lumina.Brush.AccentGradient"] = new SolidColorBrush(accent);
        var (playGrad, onPlay) = MakePlayGradient(hex, accent, on);
        r["Lumina.Brush.PlayGradient"] = playGrad;
        r["Lumina.Brush.AccentBarGradient"] = MakeVertical(playGrad);
        r["Lumina.Brush.OnPlay"] = onPlay;
    }

    static LinearGradientBrush MakeVertical(LinearGradientBrush h)
    {
        var g = new LinearGradientBrush(h.GradientStops.Clone(), new Point(0.5, 0), new Point(0.5, 1));
        g.Freeze();
        return g;
    }

    static LinearGradientBrush Grad(string c1, string c2, string c3)
    {
        Color H(string h) => (Color)ColorConverter.ConvertFromString("#" + h);
        var g = new LinearGradientBrush(
            new GradientStopCollection { new(H(c1), 0.0), new(H(c2), 0.52), new(H(c3), 1.0) },
            new Point(0, 0.5), new Point(1, 0.5));
        g.Freeze();
        return g;
    }

    static (LinearGradientBrush Brush, SolidColorBrush On) MakePlayGradient(string hex, Color accent, Color fallbackOn)
    {
        var darkText = new SolidColorBrush(Color.FromRgb(0x0B, 0x11, 0x20)); darkText.Freeze();
        var lightText = new SolidColorBrush(Colors.White); lightText.Freeze();

        return hex.ToUpperInvariant() switch
        {
            "22D3EE" => (MakeNeonGradient(), lightText),                       // Neon Aurora gradient
            "5CE1C6" => (Grad("2EE6C8", "38BDF8", "3B82F6"), darkText),   // Mint → Electric Cyan → Blue
            "6CB8FF" => (Grad("38E0FF", "3BA7FF", "3D7FFF"), darkText),   // Sky → Bright Cyan → Royal Blue
            "F5B84B" => (Grad("FDE047", "F59E0B", "EA580C"), darkText),   // Amber → Gold → Tangerine
            "F28C1E" => (Grad("FB923C", "F97316", "E11D48"), lightText),  // Orange → Tangerine → Crimson
            "FF8A7A" => (Grad("FF8A7A", "F43F5E", "BE123C"), lightText),  // Coral → Rose → Ruby
            "FF7BAC" => (Grad("F472B6", "EC4899", "9333EA"), lightText),  // Pink → Magenta → Purple
            "B8E65A" => (Grad("BEF264", "4ADE80", "10B981"), darkText),   // Lime → Neon Green → Emerald
            "A99BFF" => (Grad("A78BFA", "6366F1", "C026D3"), lightText),  // Lilac → Indigo → Fuchsia
            "D9DEE8" => (Grad("FFFFFF", "E2E8F0", "94A3B8"), darkText),   // Neutral → Pearl → Slate
            _ => (MakeFallbackGradient(accent), new SolidColorBrush(fallbackOn)),
        };
    }

    static LinearGradientBrush MakeFallbackGradient(Color accent)
    {
        var start = Mix(accent, Colors.White, 0.85);
        var end = Mix(accent, Color.FromRgb(0x0B, 0x15, 0x2A), 0.72);
        var grad = new LinearGradientBrush(
            new GradientStopCollection { new(start, 0.0), new(accent, 0.5), new(end, 1.0) },
            new Point(0, 0.5), new Point(1, 0.5));
        grad.Freeze();
        return grad;
    }

    static void Set(string name, Color c)
    {
        var r = Application.Current.Resources;
        r["Lumina.Color." + name] = c;
        r["Lumina.Brush." + name] = new SolidColorBrush(c);   // a fresh brush: the old one may be frozen by a style
    }
}
