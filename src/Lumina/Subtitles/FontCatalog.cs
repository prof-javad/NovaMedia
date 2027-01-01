using System.Windows.Media;

namespace Lumina.Subtitles;

/// <summary>
/// One row in the font picker. Custom marks a saved name that is neither installed nor added;
/// Uploaded marks a font file the user added to Nova Media's own folder, with its file name.
/// PreviewFamily is how WPF draws the row: an added font is not installed in Windows, so it
/// must be loaded from its file or the preview would silently fall back to another face.
/// </summary>
public sealed record FontChoice(
    string Name, bool PersianCapable, bool Custom = false,
    bool Uploaded = false, string? FileName = null, FontFamily? PreviewFamily = null, bool Bundled = false)
{
    /// <summary>The picker's section heading for this row.</summary>
    public string Section => Bundled ? "Built-in fonts" : Uploaded ? "Added fonts" : "Installed fonts";

    /// <summary>The family to draw previews with, resolved from the name when not carried.</summary>
    public FontFamily Family => PreviewFamily ?? new FontFamily(Name);
}

/// <summary>
/// The installed font families for the subtitle font picker, each checked for real Persian
/// glyphs so a font that would render boxes or a fallback face is easy to spot and filter out.
/// The filtering and coverage rules are pure and tested; only <see cref="Installed"/> touches WPF.
/// </summary>
public static class FontCatalog
{
    /// <summary>
    /// The letters that separate Persian from plain Arabic, plus the everyday Persian forms of
    /// yeh and kaf. A family that has all of these can set a Persian subtitle line by itself.
    /// </summary>
    public static readonly int[] PersianCodepoints =
    {
        0x067E, // peh
        0x0686, // cheh
        0x0698, // jeh
        0x06AF, // gaf
        0x06A9, // keheh, the Persian kaf
        0x06CC, // farsi yeh
    };

    /// <summary>True when a character-to-glyph map covers every Persian letter above.</summary>
    public static bool CoversPersian(IDictionary<int, ushort> characterToGlyphMap) =>
        PersianCodepoints.All(characterToGlyphMap.ContainsKey);

    /// <summary>
    /// The list as the picker shows it: added fonts first in their own section, then installed
    /// families, each in name order with duplicates and blanks removed. An added family shadows
    /// an installed one of the same name, since that is the file mpv will read. The saved name
    /// is always present: in its place when it is added or installed, or first and marked custom
    /// when it is neither, so opening the picker can never lose it.
    /// </summary>
    public static List<FontChoice> WithCurrent(
        IEnumerable<FontChoice> installed, string current, IEnumerable<FontChoice>? uploaded = null,
        IEnumerable<FontChoice>? bundled = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<FontChoice> Clean(IEnumerable<FontChoice> source, bool sort = true)
        {
            var rows = new List<FontChoice>();
            foreach (var f in source)
            {
                if (string.IsNullOrWhiteSpace(f.Name) || !seen.Add(f.Name.Trim())) continue;
                rows.Add(f with { Name = f.Name.Trim() });
            }
            if (sort) rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return rows;
        }

        // Built-in Persian fonts stay pinned first in their explicit order (IRANSansX, then B Yekan+),
        // followed by user-added fonts, then Windows installed families.
        var list = Clean(bundled ?? Array.Empty<FontChoice>(), sort: false);
        list.AddRange(Clean(uploaded ?? Array.Empty<FontChoice>()));
        list.AddRange(Clean(installed));

        var name = current.Trim();
        if (name.Length == 0) return list;
        var at = list.FindIndex(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        // Keep the saved spelling, not the family's: mpv was given exactly this string.
        // If not found yet, insert right after Built-in fonts so Built-in fonts never jump down.
        if (at >= 0) list[at] = list[at] with { Name = name };
        else
        {
            int insertAt = list.TakeWhile(f => f.Bundled).Count();
            list.Insert(insertAt, new FontChoice(name, PersianCapable: false, Custom: true));
        }
        return list;
    }

    /// <summary>Search by name, optionally only Persian-capable families. The current custom name always survives the filter.</summary>
    public static List<FontChoice> Filter(IEnumerable<FontChoice> choices, string query, bool persianOnly)
    {
        var q = query.Trim();
        return choices.Where(f =>
            (f.Custom || !persianOnly || f.PersianCapable) &&
            (q.Length == 0 || f.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Every installed family with its Persian coverage. Slow enough to run off the UI thread.</summary>
    public static List<FontChoice> Installed()
    {
        var list = new List<FontChoice>();
        foreach (var family in Fonts.SystemFontFamilies)
        {
            var name = family.Source;
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add(new FontChoice(name, HasPersianGlyphs(family)));
        }
        return list;
    }

    public static bool HasPersianGlyphs(FontFamily family)
    {
        try
        {
            foreach (var typeface in family.GetTypefaces())
            {
                if (typeface.TryGetGlyphTypeface(out var glyphs) && CoversPersian(glyphs.CharacterToGlyphMap))
                    return true;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or NotSupportedException)
        {
            // A family Windows lists but cannot open simply is not marked Persian-capable.
        }
        return false;
    }
}
