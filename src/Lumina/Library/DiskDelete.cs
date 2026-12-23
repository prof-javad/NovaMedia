using System.IO;
using System.Text.RegularExpressions;

namespace Lumina.Library;

/// <summary>
/// Safely resolves and deletes a movie/show's dedicated folder (or only its files when sharing a folder
/// or sitting directly inside a library root), never deleting a library root or another title's files.
/// </summary>
public static partial class DiskDelete
{
    public sealed record DeletePlan(IReadOnlyList<string> Folders, IReadOnlyList<string> Files)
    {
        public bool IsEmpty => Folders.Count == 0 && Files.Count == 0;
    }

    [GeneratedRegex(@"^(season\s*\d+|s\d{1,2}|specials)$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonFolderRegex();

    static readonly HashSet<string> AllowedSidecarDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "sub", "subs", "subtitle", "subtitles", "artwork", "cover", "covers", "images", "fanart", "metadata",
    };

    static string Norm(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    static bool IsSame(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool IsInside(string child, string parent)
    {
        if (IsSame(child, parent)) return false;
        var prefix = parent + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    static bool IsDriveRoot(string dir)
    {
        var root = Path.GetPathRoot(dir)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return root != null && IsSame(dir, root);
    }

    static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; } // if we cannot inspect it safely, refuse to delete the whole folder
    }

    /// <summary>
    /// Verifies directly against the filesystem that deleting <paramref name="dir"/> recursively
    /// cannot destroy hidden/unscanned video files, unrelated subfolders, or traverse junctions/symlinks.
    /// </summary>
    static bool FolderContainsOnlyTargets(string dir, HashSet<string> targetSet)
    {
        if (!Directory.Exists(dir) || IsReparsePoint(dir)) return false;

        try
        {
            var stack = new Stack<(string Path, bool InsideSidecar)>();
            stack.Push((dir, false));

            while (stack.Count > 0)
            {
                var (cur, insideSidecar) = stack.Pop();

                foreach (var file in Directory.EnumerateFiles(cur))
                {
                    var normFile = Norm(file);
                    if (IsReparsePoint(normFile)) return false;
                    if (Scanner.IsVideo(normFile) && !targetSet.Contains(normFile))
                        return false;
                }

                foreach (var sub in Directory.EnumerateDirectories(cur))
                {
                    var normSub = Norm(sub);
                    if (IsReparsePoint(normSub)) return false;

                    var name = Path.GetFileName(normSub);
                    bool allowedDir = insideSidecar
                        || AllowedSidecarDirs.Contains(name)
                        || SeasonFolderRegex().IsMatch(name);

                    if (!allowedDir)
                        return false;

                    stack.Push((normSub, insideSidecar || AllowedSidecarDirs.Contains(name)));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static DeletePlan Plan(
        IReadOnlyList<string> targetPaths,
        IReadOnlyList<string> allLibraryPaths,
        IReadOnlyList<string> libraryRoots)
    {
        var targets = targetPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && !p.Contains("://", StringComparison.Ordinal))
            .Select(Norm)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var targetSet = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);

        var roots = libraryRoots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Norm)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var others = allLibraryPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && !p.Contains("://", StringComparison.Ordinal))
            .Select(Norm)
            .Where(p => !targetSet.Contains(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool IsStrictlyInsideAnyRoot(string dir) => roots.Any(r => IsInside(dir, r));
        bool ContainsOtherLibraryFiles(string dir) => others.Any(o => IsInside(o, dir));
        bool IsSafeFolder(string dir) =>
            !IsDriveRoot(dir)
            && IsStrictlyInsideAnyRoot(dir)
            && !ContainsOtherLibraryFiles(dir)
            && FolderContainsOnlyTargets(dir, targetSet);

        var folders = new List<string>();
        var files = new List<string>();

        foreach (var file in targets)
        {
            var rawDir = Path.GetDirectoryName(file);
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                files.Add(file);
                continue;
            }

            var candidate = Norm(rawDir);
            var folderName = Path.GetFileName(candidate);
            if (SeasonFolderRegex().IsMatch(folderName))
            {
                var parentRaw = Path.GetDirectoryName(candidate);
                if (!string.IsNullOrWhiteSpace(parentRaw))
                {
                    var parent = Norm(parentRaw);
                    if (IsSafeFolder(parent))
                        candidate = parent;
                }
            }

            if (IsSafeFolder(candidate))
            {
                if (!folders.Any(f => IsSame(f, candidate) || IsInside(candidate, f)))
                {
                    folders.RemoveAll(f => IsInside(f, candidate));
                    folders.Add(candidate);
                }
            }
            else
            {
                files.Add(file);
            }
        }

        files.RemoveAll(f => folders.Any(dir => IsInside(f, dir)));
        return new DeletePlan(
            folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            files.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static List<string> Execute(DeletePlan plan)
    {
        var errors = new List<string>();

        foreach (var folder in plan.Folders)
        {
            try
            {
                var norm = Norm(folder);
                if (IsDriveRoot(norm) || !Directory.Exists(norm) || IsReparsePoint(norm)) continue;
                ClearReadOnlyAttributes(norm);
                Directory.Delete(norm, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{folder}: {ex.Message}");
            }
        }

        foreach (var file in plan.Files)
        {
            try
            {
                if (!File.Exists(file)) continue;
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{file}: {ex.Message}");
            }
        }

        return errors;
    }

    static void ClearReadOnlyAttributes(string dir)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }
    }
}
