using System.IO;
using System.Windows;

namespace Lumina.Ui;

/// <summary>
/// The app's typeface (Inter) is compiled into the program as a resource. The player's on-screen controller is drawn by
/// libmpv, which can only read fonts from a folder, so the files are written once to a folder of the app's own.
/// Fonts the user adds for subtitles live in the same folder, so one sub-fonts-dir reaches both;
/// it sits under the app data folder and follows portable mode like everything else.
/// </summary>
public static class AppFonts
{
    public static readonly string[] Files =
    {
        "Inter-Regular.ttf", "Inter-Medium.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf", "Inter-ExtraBold.ttf",
        "IRANSansX-Regular.ttf", "IRANSansX-Bold.ttf", "BYekanPlus-Regular.ttf", "BYekanPlus-Bold.ttf",
    };

    /// <summary>Bundled Persian subtitle fonts shown first in the subtitle font picker (cannot be removed).</summary>
    public static readonly string[] BundledSubtitleFiles =
    {
        "IRANSansX-Regular.ttf", "IRANSansX-Bold.ttf", "BYekanPlus-Regular.ttf", "BYekanPlus-Bold.ttf",
    };

    public static string Folder
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("LUMINA_FONTS");
            return string.IsNullOrEmpty(root) ? Path.Combine(Lumina.Windows.AppPaths.Data, "fonts") : root;
        }
    }

    /// <summary>Writes the font files if they are missing or a different size. Returns the folder, or null when it could not be written.</summary>
    public static string? EnsureOnDisk()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var name in Files)
            {
                System.Windows.Resources.StreamResourceInfo? info;
                try { info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Fonts/{name}", UriKind.Absolute)); }
                catch (IOException) { return null; }      // a build without the typeface (the public source has none): the program falls back to Segoe UI
                if (info == null) return null;
                using var src = info.Stream;
                var dest = Path.Combine(Folder, name);
                if (File.Exists(dest) && new FileInfo(dest).Length == src.Length) continue;
                using var o = File.Create(dest);
                src.CopyTo(o);
            }
            return Folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
        {
            Lumina.Diagnostics.Log.Error("Could not write the font files for the player", e);
            return null;
        }
    }
}
