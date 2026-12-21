using System.Globalization;
using System.IO;

namespace Lumina.Settings;

/// <summary>One selectable startup intro video (built-in inside Assets\Brand\Intros or user-added inside AppData\intros).</summary>
public sealed record IntroOption(string Id, string Label, string Path, bool IsCustom);

/// <summary>
/// Discovers bundled and custom intro videos, resolves the active intro choice safely,
/// and manages adding/removing user-supplied intro videos without touching bundled files.
/// </summary>
public static class IntroLibrary
{
    public const string BuiltinPrefix = "builtin:";
    public const string CustomPrefix = "custom:";

    /// <summary>Default built-in intro filename used when no explicit intro is selected or a custom selection is missing.</summary>
    public const string DefaultBuiltinFile = "Wednesday.webm";

    static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".m4v", ".avi",
    };

    public static string BuiltinDir =>
        Environment.GetEnvironmentVariable("LUMINA_INTRO_BUILTIN_DIR") is { Length: > 0 } d
            ? d
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "Intros");

    public static string CustomDir =>
        Environment.GetEnvironmentVariable("LUMINA_INTRO_CUSTOM_DIR") is { Length: > 0 } d
            ? d
            : Path.Combine(Lumina.Windows.AppPaths.Data, "intros");

    public static string FileFilter => "Video files (*.mp4;*.webm;*.mkv;*.mov;*.m4v;*.avi)|*.mp4;*.webm;*.mkv;*.mov;*.m4v;*.avi|All files (*.*)|*.*";

    public static string FormatLabel(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName)
            .Replace('_', ' ')
            .Replace('-', ' ')
            .Trim();
        if (stem.Length == 0) return fileName;

        // Keep already mixed/uppercase names intact; title-case all-lowercase names like "star wars".
        if (stem.Any(char.IsUpper)) return stem;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(stem);
    }

    public static IReadOnlyList<IntroOption> ListAll(string? builtinDir = null, string? customDir = null)
    {
        var bDir = builtinDir ?? BuiltinDir;
        var cDir = customDir ?? CustomDir;
        var list = new List<IntroOption>();

        void AddFrom(string dir, string prefix, bool isCustom)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                var files = Directory.EnumerateFiles(dir)
                    .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
                    .OrderBy(f => FormatLabel(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
                foreach (var full in files)
                {
                    var name = Path.GetFileName(full);
                    list.Add(new IntroOption(prefix + name, FormatLabel(name), full, isCustom));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        AddFrom(bDir, BuiltinPrefix, isCustom: false);
        AddFrom(cDir, CustomPrefix, isCustom: true);
        return list;
    }

    public static IntroOption? Resolve(string? selectedId, string? builtinDir = null, string? customDir = null)
    {
        var all = ListAll(builtinDir, customDir);
        if (all.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(selectedId))
        {
            var hit = all.FirstOrDefault(x => string.Equals(x.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (hit != null && File.Exists(hit.Path)) return hit;
        }

        if (!string.IsNullOrWhiteSpace(DefaultBuiltinFile))
        {
            var defHit = all.FirstOrDefault(x => !x.IsCustom && string.Equals(Path.GetFileName(x.Path), DefaultBuiltinFile, StringComparison.OrdinalIgnoreCase));
            if (defHit != null && File.Exists(defHit.Path)) return defHit;
        }

        return all.FirstOrDefault(x => !x.IsCustom && File.Exists(x.Path))
            ?? all.FirstOrDefault(x => File.Exists(x.Path));
    }

    public static string? ResolvePath(string? selectedId, string? builtinDir = null, string? customDir = null) =>
        Resolve(selectedId, builtinDir, customDir)?.Path;

    public static IntroOption AddCustom(string sourcePath, string? customDir = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Intro video file not found.", sourcePath);

        var ext = Path.GetExtension(sourcePath);
        if (!VideoExtensions.Contains(ext))
            throw new NotSupportedException($"Unsupported intro video format: {ext}");

        var dir = customDir ?? CustomDir;
        Directory.CreateDirectory(dir);

        var baseName = Path.GetFileNameWithoutExtension(sourcePath).Trim();
        if (baseName.Length == 0) baseName = "Intro";
        var destName = baseName + ext;
        var destPath = Path.Combine(dir, destName);

        for (int n = 2; File.Exists(destPath); n++)
        {
            destName = $"{baseName} ({n}){ext}";
            destPath = Path.Combine(dir, destName);
        }

        File.Copy(sourcePath, destPath, overwrite: false);
        return new IntroOption(CustomPrefix + destName, FormatLabel(destName), destPath, IsCustom: true);
    }

    public static bool RemoveCustom(string? id, string? customDir = null)
    {
        if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var fileName = id[CustomPrefix.Length..];
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        var dir = Path.GetFullPath(customDir ?? CustomDir);
        var full = Path.GetFullPath(Path.Combine(dir, fileName));
        if (!full.StartsWith(dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!File.Exists(full)) return false;
        File.Delete(full);
        return true;
    }
}
