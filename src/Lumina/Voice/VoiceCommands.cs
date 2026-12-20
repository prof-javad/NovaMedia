using System.Text.Json;

namespace Lumina.Voice;

public enum VoiceActionKind { Key, Lumina, App }

/// <summary>One voice command mapping a spoken English phrase to either a global keyboard key or a direct Lumina action.</summary>
public sealed record VoiceCommand(string Phrase, VoiceActionKind Kind, string Target, bool Enabled = true);

/// <summary>Default voice commands, JSON storage, phrase normalization, and Vosk dynamic grammar builder.</summary>
public static class VoiceCommands
{
    static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public sealed record PlayerOption(string Id, string Label);

    public static readonly IReadOnlyList<PlayerOption> Players = new PlayerOption[]
    {
        new("lumina", "Nova Media"),
        new("vlc", "VLC"),
        new("mpc-hc", "MPC-HC"),
        new("mpc-be", "MPC-BE"),
        new("potplayer", "PotPlayer"),
        new("mpv", "mpv"),
        new("mpvnet", "mpv.net"),
        new("custom", "Another program"),
    };

    public sealed record AppAction(string Id, string Label, string DefaultPhrase);

    public static readonly IReadOnlyList<AppAction> AppActions = new AppAction[]
    {
        new("find-subtitles", "Find missing subtitles", "Find Subtitles"),
        new("rescan", "Rescan folders", "Rescan"),
        new("app-fullscreen", "Show Nova Media (fullscreen)", "Show Nova"),
        new("continue-watching", "Continue watching (play immediately)", "Continue Watching"),
        new("theme-light", "Switch theme to Light", "Light Theme"),
        new("theme-dark", "Switch theme to Dark", "Dark Theme"),
        new("theme-neon", "Switch theme to Neon Aurora", "Neon Theme"),
        new("nav-home", "Go to Home", "Show Home"),
        new("nav-movies", "Open Movies", "Show Movies"),
        new("nav-shows", "Open TV shows", "Show TV Shows"),
        new("nav-unwatched", "Open Unwatched", "Show Unwatched"),
        new("nav-folders", "Open Folders", "Show Folders"),
        new("nav-playlists", "Open Playlists", "Show Playlist"),
        new("nav-settings", "Open Settings", "Show Settings"),
        new("quick-setup", "Open Quick Setup", "Show Quick Setup"),
        new("minimize-app", "Minimize Nova Media", "Hide Nova"),
        new("play-random", "Play random unwatched title", "Play Random"),
        new("watch-trailer", "Watch trailer of selected title", "Show Trailer"),
        new("close-trailer", "Close trailer and return", "Close Trailer"),
    };

    static readonly Dictionary<string, (string Old, string New)> LegacyAppPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["app-fullscreen"] = ("App Fullscreen", "Show Nova"),
        ["theme-light"] = ("Light", "Light Theme"),
        ["theme-dark"] = ("Dark", "Dark Theme"),
        ["theme-neon"] = ("Neon", "Neon Theme"),
        ["nav-home"] = ("Go Home", "Show Home"),
        ["nav-movies"] = ("Open Movies", "Show Movies"),
        ["nav-shows"] = ("Open Shows", "Show TV Shows"),
        ["nav-settings"] = ("Open Settings", "Show Settings"),
        ["minimize-app"] = ("Minimize", "Hide Nova"),
        ["watch-trailer"] = ("Watch Trailer", "Show Trailer"),
    };

    static VoiceCommand MigrateAppPhrase(VoiceCommand c)
    {
        c = StripWakeWord(c);
        if (LegacyAppPhrases.TryGetValue(c.Target, out var map) && string.Equals(c.Phrase, map.Old, StringComparison.OrdinalIgnoreCase))
            return c with { Phrase = map.New };
        return c;
    }

    /// <summary>Older builds put a wake word in front of every phrase ("Nova Pause"). The app uses none now, so it is dropped
    /// from saved commands as well, and the user speaks only the command itself ("Pause").</summary>
    static VoiceCommand StripWakeWord(VoiceCommand c)
    {
        var phrase = (c.Phrase ?? "").Trim();
        foreach (var wake in new[] { "Nova", "Nora" })
        {
            if (string.Equals(phrase, wake, StringComparison.OrdinalIgnoreCase))
                return c with { Phrase = "", Enabled = false };   // the wake word alone is not a command
            if (phrase.StartsWith(wake + " ", StringComparison.OrdinalIgnoreCase))
                return c with { Phrase = phrase[(wake.Length + 1)..].Trim() };
        }
        return c;
    }

    public static IReadOnlyList<VoiceCommand> DefaultAppCommands =>
        AppActions.Select(a => new VoiceCommand(a.DefaultPhrase, VoiceActionKind.App, a.Id, true)).ToList();

    public static IReadOnlyList<VoiceCommand> ParseApp(string? json)
    {
        var defaults = DefaultAppCommands.ToList();
        if (string.IsNullOrWhiteSpace(json)) return defaults;
        try
        {
            var saved = JsonSerializer.Deserialize<List<VoiceCommand>>(json, JsonOpts);
            if (saved is not { Count: > 0 }) return defaults;
            var byId = saved.Where(c => c.Kind == VoiceActionKind.App).ToDictionary(c => c.Target, StringComparer.OrdinalIgnoreCase);
            return AppActions.Select(a => byId.TryGetValue(a.Id, out var c)
                ? MigrateAppPhrase(c with { Kind = VoiceActionKind.App, Target = a.Id })
                : new VoiceCommand(a.DefaultPhrase, VoiceActionKind.App, a.Id, true)).ToList();
        }
        catch { return defaults; }
    }

    public static AppAction? FindAppAction(string? id) =>
        AppActions.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    public static readonly IReadOnlyList<VoiceCommand> Defaults = ForPlayer("lumina");

    /// <summary>Returns the default voice commands mapped to each supported player's standard hotkeys.</summary>
    public static IReadOnlyList<VoiceCommand> ForPlayer(string? playerId) => (playerId ?? "").ToLowerInvariant() switch
    {
        "vlc" => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Stop", VoiceActionKind.Key, "s", true),
            new("Mute", VoiceActionKind.Key, "m", true),
            new("Fullscreen", VoiceActionKind.Key, "f", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "Alt+RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "Alt+LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "Ctrl+UP", true),
            new("Volume Down", VoiceActionKind.Key, "Ctrl+DOWN", true),
            new("Next", VoiceActionKind.Key, "n", true),
            new("Previous", VoiceActionKind.Key, "p", true),
            new("Subtitle", VoiceActionKind.Key, "v", true),
            new("Audio", VoiceActionKind.Key, "b", true),
        },
        "mpc-hc" or "mpc-be" => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Mute", VoiceActionKind.Key, "Ctrl+m", true),
            new("Fullscreen", VoiceActionKind.Key, "Alt+ENTER", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "UP", true),
            new("Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Next", VoiceActionKind.Key, "Ctrl+PGDWN", true),
            new("Previous", VoiceActionKind.Key, "Ctrl+PGUP", true),
            new("Subtitle", VoiceActionKind.Key, "s", true),
            new("Audio", VoiceActionKind.Key, "a", true),
            new("Stop", VoiceActionKind.Key, "Alt+x", true),
        },
        "potplayer" => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Mute", VoiceActionKind.Key, "m", true),
            new("Fullscreen", VoiceActionKind.Key, "Alt+ENTER", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "UP", true),
            new("Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Next", VoiceActionKind.Key, "PGDWN", true),
            new("Previous", VoiceActionKind.Key, "PGUP", true),
            new("Subtitle", VoiceActionKind.Key, "l", true),
            new("Audio", VoiceActionKind.Key, "a", true),
            new("Stop", VoiceActionKind.Key, "F4", true),
        },
        "mpv" or "mpvnet" => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Mute", VoiceActionKind.Key, "m", true),
            new("Fullscreen", VoiceActionKind.Key, "f", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "0", true),
            new("Volume Down", VoiceActionKind.Key, "9", true),
            new("Next", VoiceActionKind.Key, "Shift+.", true),
            new("Previous", VoiceActionKind.Key, "Shift+,", true),
            new("Subtitle", VoiceActionKind.Key, "j", true),
            new("Audio", VoiceActionKind.Key, "SHARP", true),
            new("Stop", VoiceActionKind.Key, "q", true),
        },
        "custom" => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Mute", VoiceActionKind.Key, "m", true),
            new("Fullscreen", VoiceActionKind.Key, "f", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "UP", true),
            new("Volume Down", VoiceActionKind.Key, "DOWN", true),
        },
        _ => new VoiceCommand[]
        {
            new("Pause", VoiceActionKind.Key, "SPACE", true),
            new("Play", VoiceActionKind.Key, "SPACE", true),
            new("Mute", VoiceActionKind.Key, "m", true),
            new("Fullscreen", VoiceActionKind.Key, "f", true),
            new("Back", VoiceActionKind.Key, "ESC", true),
            new("Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Volume Up", VoiceActionKind.Key, "UP", true),
            new("Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Next", VoiceActionKind.Key, "N", true),
            new("Previous", VoiceActionKind.Key, "P", true),
            new("Subtitle", VoiceActionKind.Key, "v", true),
            new("Audio", VoiceActionKind.Key, "b", true),
            new("Stop", VoiceActionKind.Key, "q", true),
        },
    };

    public static IReadOnlyList<VoiceCommand> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Defaults.ToList();
        try
        {
            var list = JsonSerializer.Deserialize<List<VoiceCommand>>(json, JsonOpts);
            return list is { Count: > 0 } ? list.Select(StripWakeWord).ToList() : Defaults.ToList();
        }
        catch { return Defaults.ToList(); }
    }

    public static string Serialize(IReadOnlyList<VoiceCommand> commands) =>
        JsonSerializer.Serialize(commands, JsonOpts);

    public static string Normalize(string? phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return "";
        Span<char> buf = stackalloc char[phrase.Length];
        int n = 0;
        bool prevSpace = true;
        foreach (var ch in phrase)
        {
            if (char.IsLetterOrDigit(ch) || ch == '\'')
            {
                buf[n++] = char.ToLowerInvariant(ch);
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                buf[n++] = ' ';
                prevSpace = true;
            }
        }
        while (n > 0 && buf[n - 1] == ' ') n--;
        return new string(buf[..n]);
    }

    /// <summary>Builds a closed-set Vosk grammar JSON array (all enabled command phrases + "[unk]") for fast, accurate matching.</summary>
    public static string BuildGrammarJson(IEnumerable<VoiceCommand> commands)
    {
        var phrases = commands
            .Where(c => c.Enabled)
            .Select(c => Normalize(c.Phrase))
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (phrases.Count == 0) return "[]";
        phrases.Add("[unk]");
        return JsonSerializer.Serialize(phrases);
    }

    public static VoiceCommand? Match(string? recognizedText, IReadOnlyList<VoiceCommand> commands)
    {
        var norm = Normalize(recognizedText);
        if (norm.Length == 0) return null;
        if (norm.Contains("unk", StringComparison.Ordinal))
        {
            var cleaned = string.Join(' ', norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t != "unk"));
            norm = cleaned;
            if (norm.Length == 0) return null;
        }
        foreach (var c in commands)
        {
            if (!c.Enabled) continue;
            if (Normalize(c.Phrase) == norm) return c;
        }
        return null;
    }

    /// <summary>Extracts the "text" or "partial" field from Vosk's JSON result without allocating a DOM tree.</summary>
    public static string ExtractVoskText(string? voskJson, string property = "text")
    {
        if (string.IsNullOrWhiteSpace(voskJson)) return "";
        try
        {
            using var doc = JsonDocument.Parse(voskJson);
            return doc.RootElement.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() ?? ""
                : "";
        }
        catch { return ""; }
    }
}
