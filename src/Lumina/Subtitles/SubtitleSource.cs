using System.IO;
using Lumina.Metadata;
using Lumina.Settings;

namespace Lumina.Subtitles;

public record SubtitleChoice(string Label, SubHit? OsHit, SubsourceHit? SsHit);

/// <summary>
/// Routes all subtitle search, download, and cache lookups through the single active subtitle source
/// selected in Settings (Accounts -> Subtitle source: either OpenSubtitles or Subsource, never both).
/// </summary>
public static class SubtitleSource
{
    public static bool IsSubsource =>
        string.Equals(AppSettings.Get("subtitles.source"), "subsource", StringComparison.OrdinalIgnoreCase);

    public static string ActiveName => IsSubsource ? "Subsource" : "OpenSubtitles";

    public static bool HasActiveKey =>
        !string.IsNullOrEmpty(IsSubsource ? Config.SubsourceKey : Config.OpenSubtitlesKey);

    public static string MissingKeyMessage =>
        IsSubsource
            ? "Add a Subsource key in Settings to search for subtitles"
            : "Add an OpenSubtitles key in Settings to search for subtitles";

    public static async Task<List<SubtitleChoice>> SearchCandidatesAsync(string videoPath, string title, int? year, int? season, int? episode)
    {
        if (IsSubsource)
        {
            var hits = await Subsource.SearchAsync(title, year, season, episode);
            return hits.Select(h => new SubtitleChoice(Subsource.Describe(h), null, h)).ToList();
        }
        var osHits = await OpenSubtitles.SearchAsync(videoPath, title, year, season, episode);
        return osHits.Select(h => new SubtitleChoice(OpenSubtitles.Describe(h), h, null)).ToList();
    }

    public static async Task<string> ChooseCandidateAsync(string videoPath, SubtitleChoice choice, int? episode)
    {
        var path = choice.SsHit != null
            ? await Subsource.ChooseAsync(videoPath, choice.SsHit, episode)
            : await OpenSubtitles.ChooseAsync(videoPath, choice.OsHit!);
        var lang = choice.SsHit?.Language ?? choice.OsHit?.Language;
        return SaveBesideVideo(videoPath, path, lang);
    }

    public static async Task<SubResult> FetchAsync(string videoPath, string title, int? year, int? season, int? episode)
    {
        var res = IsSubsource
            ? await Subsource.FetchAsync(videoPath, title, year, season, episode)
            : await OpenSubtitles.FetchAsync(videoPath, title, year, season, episode);
        if (res.Path == null) return res;
        var finalPath = SaveBesideVideo(videoPath, res.Path, res.Language);
        return res with { Path = finalPath };
    }

    /// <summary>
    /// Saves a copy of the downloaded subtitle next to the video file (e.g. Movie.fa.srt) when enabled.
    /// Falls back to the cached path if the video is a network stream or its folder is read-only.
    /// </summary>
    public static string SaveBesideVideo(string videoPath, string downloadedPath, string? language)
    {
        if (!AppSettings.Bool("subtitles.saveBesideVideo") || videoPath.Contains("://")) return downloadedPath;
        try
        {
            var dir = Path.GetDirectoryName(videoPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return downloadedPath;
            var stem = Path.GetFileNameWithoutExtension(videoPath);
            var ext = Path.GetExtension(downloadedPath);
            if (string.IsNullOrEmpty(ext)) ext = ".srt";
            var langPart = string.IsNullOrWhiteSpace(language) ? "" : "." + language.Trim().ToLowerInvariant();
            var sidecar = Path.Combine(dir, $"{stem}{langPart}{ext}");
            File.Copy(downloadedPath, sidecar, overwrite: true);
            return sidecar;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Lumina.Diagnostics.Log.Error($"Could not save subtitle next to {videoPath}", e);
            return downloadedPath;
        }
    }

    public static string? Cached(string videoPath, string? osHash) =>
        IsSubsource
            ? Subsource.Cached(videoPath)
            : OpenSubtitles.Cached(videoPath, osHash);
}
