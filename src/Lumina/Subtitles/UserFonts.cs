using System.IO;
using System.Windows.Markup;
using System.Windows.Media;

namespace Lumina.Subtitles;

/// <summary>Why a font file could not be added or removed, in words the picker can show as-is.</summary>
public sealed class UserFontException(string message) : Exception(message);

/// <summary>
/// Font files the user added without installing them in Windows. They are copied into Nova
/// Media's own fonts folder (under the app data folder, portable-aware, beside the bundled
/// Inter), which mpv already reads through sub-fonts-dir, so an added font works for playback
/// and live apply exactly like an installed one. Import validates before copying and leaves
/// nothing behind on failure.
/// </summary>
public static class UserFonts
{
    public static string Folder => Lumina.Ui.AppFonts.Folder;

    public static readonly string[] Extensions = { ".ttf", ".otf", ".ttc" };

    const long MaxBytes = 64L * 1024 * 1024;

    public static bool IsSupportedFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The name to store a file under: itself, or numbered when taken. Never overwrites.</summary>
    public static string DestinationFileName(IEnumerable<string> existingFileNames, string fileName)
    {
        var taken = new HashSet<string>(existingFileNames, StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(fileName)) return fileName;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){ext}";
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    /// <summary>The family name to show and save: the English name when the font carries one, else its first.</summary>
    public static string? PickFamilyName(IEnumerable<KeyValuePair<XmlLanguage, string>> familyNames)
    {
        var names = familyNames.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToList();
        if (names.Count == 0) return null;
        var english = names.FirstOrDefault(kv =>
            kv.Key.IetfLanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        return (english.Value ?? names[0].Value).Trim();
    }

    /// <summary>What the subtitle font becomes when the added font in use is removed.</summary>
    public static string FallbackAfterRemoval(string current, string removed, string fallback) =>
        string.Equals(current.Trim(), removed.Trim(), StringComparison.OrdinalIgnoreCase) ? fallback : current;

    /// <summary>Every added font, one row per family, with preview family loaded from its file.</summary>
    public static List<FontChoice> List()
    {
        var rows = new List<FontChoice>();
        if (!Directory.Exists(Folder)) return rows;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(Folder).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsSupportedFile(path)) continue;
            if (Lumina.Ui.AppFonts.Files.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var family in FamiliesIn(path))
            {
                if (PickFamilyName(family.FamilyNames) is not { } name || !seen.Add(name)) continue;
                rows.Add(new FontChoice(
                    name, FontCatalog.HasPersianGlyphs(family),
                    Uploaded: true, FileName: Path.GetFileName(path), PreviewFamily: family));
            }
        }
        return rows;
    }

    /// <summary>Bundled Persian subtitle fonts (IRANSansX first, then B Yekan+), loaded from Nova Media's fonts folder.</summary>
    public static List<FontChoice> BundledSubtitle()
    {
        var rows = new List<FontChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(Folder)) Lumina.Ui.AppFonts.EnsureOnDisk();
        foreach (var fileName in Lumina.Ui.AppFonts.BundledSubtitleFiles)
        {
            var path = Path.Combine(Folder, fileName);
            if (!File.Exists(path)) continue;
            foreach (var family in FamiliesIn(path))
            {
                if (PickFamilyName(family.FamilyNames) is not { } name || !seen.Add(name)) continue;
                rows.Add(new FontChoice(
                    name, FontCatalog.HasPersianGlyphs(family),
                    FileName: fileName, PreviewFamily: family, Bundled: true));
            }
        }
        return rows;
    }

    /// <summary>The preview family for a saved name when it is a bundled or added font, else null.</summary>
    public static FontFamily? PreviewFamilyFor(string name)
    {
        var key = name.Trim();
        return BundledSubtitle().FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))?.PreviewFamily
            ?? List().FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))?.PreviewFamily;
    }

    /// <summary>
    /// Copy a font file in and return its row. The file is read and validated first, copied to a
    /// temporary name, validated again in place, and only then moved to its final name, so a
    /// corrupt or unreadable file leaves no partial copy behind.
    /// </summary>
    public static FontChoice Import(string sourcePath)
    {
        if (!IsSupportedFile(sourcePath))
            throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" is not a font file Nova Media can add. Use a .ttf, .otf or .ttc file.");
        if (!File.Exists(sourcePath))
            throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" could not be found.");
        if (new FileInfo(sourcePath).Length is 0 or > MaxBytes)
            throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" is empty or too large to be a font file.");

        var families = FamiliesIn(sourcePath);
        var named = families
            .Select(f => (Family: f, Name: PickFamilyName(f.FamilyNames)))
            .Where(x => x.Name is not null)
            .ToList();
        if (named.Count == 0)
            throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" could not be read as a font. It may be damaged, so nothing was added.");

        Directory.CreateDirectory(Folder);
        // The bundled Inter file names are taken too: an added file must never shadow them,
        // and the listing skips those names so the controller typeface is not offered as added.
        var destName = DestinationFileName(
            Directory.EnumerateFiles(Folder).Select(Path.GetFileName).OfType<string>()
                .Concat(Lumina.Ui.AppFonts.Files),
            Path.GetFileName(sourcePath));
        var temp = Path.Combine(Folder, ".adding-" + Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath));
        try
        {
            File.Copy(sourcePath, temp);
            if (FamiliesIn(temp).Count == 0)
                throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" could not be read as a font. It may be damaged, so nothing was added.");
            File.Move(temp, Path.Combine(Folder, destName));
        }
        catch (UserFontException) { TryDelete(temp); throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new UserFontException($"\"{Path.GetFileName(sourcePath)}\" could not be copied into Nova Media's fonts folder: {e.Message}");
        }

        var first = named[0];
        var destDir = new Uri(Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
        return new FontChoice(
            first.Name!, FontCatalog.HasPersianGlyphs(first.Family),
            Uploaded: true, FileName: destName,
            PreviewFamily: new FontFamily(destDir, $"./#{first.Name}"));
    }

    /// <summary>
    /// Delete every added file carrying this family. Returns how many files went. A file the
    /// player still holds open fails honestly and stays listed.
    /// </summary>
    public static int Remove(string familyName)
    {
        var removed = 0;
        if (!Directory.Exists(Folder)) return 0;
        foreach (var path in Directory.EnumerateFiles(Folder).ToList())
        {
            if (!IsSupportedFile(path)) continue;
            if (Lumina.Ui.AppFonts.Files.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) continue;
            var carries = FamiliesIn(path).Any(f =>
                string.Equals(PickFamilyName(f.FamilyNames), familyName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!carries) continue;
            try { File.Delete(path); removed++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new UserFontException(
                    $"\"{familyName}\" could not be removed because its file is in use. Stop playback and try again.");
            }
        }
        return removed;
    }

    /// <summary>The families inside a single font file, empty when it cannot be read as one. A .ttc can hold several.</summary>
    public static List<FontFamily> FamiliesIn(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var ext = Path.GetExtension(full);
            var dir = Path.GetDirectoryName(full);
            if (!string.Equals(ext, ".ttc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dir))
            {
                // Read name ID 1 (Font Family) directly from this file's SFNT header:
                // unlike Fonts.GetFontFamilies (reads the whole folder) or GlyphTypeface (hits a WPF FontCache NRE on copies).
                var name = ReadSfntFamilyName(full);
                if (string.IsNullOrWhiteSpace(name)) return new List<FontFamily>();
                return new List<FontFamily> { new(new Uri(dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar), $"./#{name}") };
            }
            return Fonts.GetFontFamilies(new Uri(full)).ToList();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or FileFormatException or UriFormatException or NotSupportedException)
        {
            return new List<FontFamily>();
        }
    }

    static string? ReadSfntFamilyName(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var br = new BinaryReader(fs);
        if (fs.Length < 12) return null;
        uint sfnt = ReadBEU32(br);
        if (sfnt != 0x00010000 && sfnt != 0x4F54544F) return null; // TrueType or OpenType CFF
        int numTables = ReadBEU16(br);
        fs.Seek(6, SeekOrigin.Current); // searchRange, entrySelector, rangeShift
        uint nameOffset = 0, nameLen = 0;
        for (int i = 0; i < numTables; i++)
        {
            if (fs.Position + 16 > fs.Length) return null;
            uint tag = ReadBEU32(br);
            fs.Seek(4, SeekOrigin.Current); // checksum
            uint off = ReadBEU32(br);
            uint len = ReadBEU32(br);
            if (tag == 0x6E616D65) { nameOffset = off; nameLen = len; break; } // 'name'
        }
        if (nameOffset == 0 || nameLen < 6 || nameOffset + nameLen > fs.Length) return null;
        fs.Seek(nameOffset, SeekOrigin.Begin);
        ReadBEU16(br); // format
        int count = ReadBEU16(br);
        int storageOff = ReadBEU16(br);
        string? first = null;
        for (int i = 0; i < count; i++)
        {
            if (fs.Position + 12 > nameOffset + nameLen) break;
            int platformId = ReadBEU16(br);
            int encodingId = ReadBEU16(br);
            int langId = ReadBEU16(br);
            int nameId = ReadBEU16(br);
            int strLen = ReadBEU16(br);
            int strOff = ReadBEU16(br);
            if (nameId != 1 && nameId != 16) continue;
            long pos = nameOffset + storageOff + strOff;
            if (strLen <= 0 || pos < 0 || pos + strLen > fs.Length) continue;
            var save = fs.Position;
            fs.Seek(pos, SeekOrigin.Begin);
            var bytes = br.ReadBytes(strLen);
            fs.Seek(save, SeekOrigin.Begin);
            string? val = (platformId == 3 && (encodingId == 1 || encodingId == 10)) || platformId == 0
                ? System.Text.Encoding.BigEndianUnicode.GetString(bytes).Trim('\0', ' ')
                : platformId == 1 && encodingId == 0
                    ? System.Text.Encoding.Latin1.GetString(bytes).Trim('\0', ' ')
                    : null;
            if (string.IsNullOrWhiteSpace(val)) continue;
            if (nameId == 1 && platformId == 3 && langId == 0x0409) return val; // English Windows family name
            first ??= val;
        }
        return first;
    }

    static ushort ReadBEU16(BinaryReader br) => (ushort)((br.ReadByte() << 8) | br.ReadByte());
    static uint ReadBEU32(BinaryReader br) => ((uint)ReadBEU16(br) << 16) | ReadBEU16(br);

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
