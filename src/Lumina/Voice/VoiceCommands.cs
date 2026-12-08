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
        new("find-subtitles", "Find missing subtitles", "Nora Find Subtitles"),
        new("rescan", "Rescan folders", "Nora Rescan"),
        new("app-fullscreen", "Make Nova Media fullscreen", "Nora App Fullscreen"),
        new("app-exit-fullscreen", "Exit Nova Media fullscreen", "Nora Exit Fullscreen"),
        new("continue-watching", "Continue watching (play immediately)", "Nora Continue Watching"),
        new("theme-light", "Switch theme to Light", "Nora Light"),
        new("theme-dark", "Switch theme to Dark", "Nora Dark"),
        new("theme-neon", "Switch theme to Neon Aurora", "Nora Neon"),
        new("nav-home", "Go to Home", "Nora Go Home"),
        new("nav-movies", "Open Movies", "Nora Open Movies"),
        new("nav-shows", "Open TV shows", "Nora Open Shows"),
        new("nav-settings", "Open Settings", "Nora Open Settings"),
        new("show-app", "Show Nova Media window", "Nora Show App"),
        new("minimize-app", "Minimize Nova Media", "Nora Minimize"),
        new("play-random", "Play random unwatched title", "Nora Play Random"),
        new("stop-playback", "Stop playback", "Nora Stop Playback"),
    };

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
                ? c with { Kind = VoiceActionKind.App, Target = a.Id }
                : new VoiceCommand(a.DefaultPhrase, VoiceActionKind.App, a.Id, true)).ToList();
        }
        catch { return defaults; }
    }

    public static AppAction? FindAppAction(string? id) =>
        AppActions.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    public static readonly IReadOnlyList<VoiceCommand> Defaults = ForPlayer("lumina");

    /// <summary>Returns default "Nora ..." voice commands mapped to each supported player's standard hotkeys.</summary>
    public static IReadOnlyList<VoiceCommand> ForPlayer(string? playerId) => (playerId ?? "").ToLowerInvariant() switch
    {
        "vlc" => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Stop", VoiceActionKind.Key, "s", true),
            new("Nora Mute", VoiceActionKind.Key, "m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "f", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "Alt+RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "Alt+LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "Ctrl+UP", true),
            new("Nora Volume Down", VoiceActionKind.Key, "Ctrl+DOWN", true),
            new("Nora Next", VoiceActionKind.Key, "n", true),
            new("Nora Previous", VoiceActionKind.Key, "p", true),
            new("Nora Subtitle", VoiceActionKind.Key, "v", true),
            new("Nora Audio", VoiceActionKind.Key, "b", true),
        },
        "mpc-hc" or "mpc-be" => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Mute", VoiceActionKind.Key, "Ctrl+m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "Alt+ENTER", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "UP", true),
            new("Nora Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Nora Next", VoiceActionKind.Key, "Ctrl+PGDWN", true),
            new("Nora Previous", VoiceActionKind.Key, "Ctrl+PGUP", true),
            new("Nora Subtitle", VoiceActionKind.Key, "s", true),
            new("Nora Audio", VoiceActionKind.Key, "a", true),
            new("Nora Stop", VoiceActionKind.Key, "Alt+x", true),
        },
        "potplayer" => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Mute", VoiceActionKind.Key, "m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "Alt+ENTER", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "UP", true),
            new("Nora Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Nora Next", VoiceActionKind.Key, "PGDWN", true),
            new("Nora Previous", VoiceActionKind.Key, "PGUP", true),
            new("Nora Subtitle", VoiceActionKind.Key, "l", true),
            new("Nora Audio", VoiceActionKind.Key, "a", true),
            new("Nora Stop", VoiceActionKind.Key, "F4", true),
        },
        "mpv" or "mpvnet" => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Mute", VoiceActionKind.Key, "m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "f", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "0", true),
            new("Nora Volume Down", VoiceActionKind.Key, "9", true),
            new("Nora Next", VoiceActionKind.Key, "Shift+.", true),
            new("Nora Previous", VoiceActionKind.Key, "Shift+,", true),
            new("Nora Subtitle", VoiceActionKind.Key, "j", true),
            new("Nora Audio", VoiceActionKind.Key, "SHARP", true),
            new("Nora Stop", VoiceActionKind.Key, "q", true),
        },
        "custom" => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Mute", VoiceActionKind.Key, "m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "f", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "UP", true),
            new("Nora Volume Down", VoiceActionKind.Key, "DOWN", true),
        },
        _ => new VoiceCommand[]
        {
            new("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new("Nora Play", VoiceActionKind.Key, "SPACE", true),
            new("Nora Mute", VoiceActionKind.Key, "m", true),
            new("Nora Fullscreen", VoiceActionKind.Key, "f", true),
            new("Nora Back", VoiceActionKind.Key, "ESC", true),
            new("Nora Skip Forward", VoiceActionKind.Key, "RIGHT", true),
            new("Nora Skip Back", VoiceActionKind.Key, "LEFT", true),
            new("Nora Volume Up", VoiceActionKind.Key, "UP", true),
            new("Nora Volume Down", VoiceActionKind.Key, "DOWN", true),
            new("Nora Next", VoiceActionKind.Key, "N", true),
            new("Nora Previous", VoiceActionKind.Key, "P", true),
            new("Nora Subtitle", VoiceActionKind.Key, "v", true),
            new("Nora Audio", VoiceActionKind.Key, "b", true),
            new("Nora Stop", VoiceActionKind.Key, "q", true),
        },
    };

    public static IReadOnlyList<VoiceCommand> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Defaults.ToList();
        try
        {
            var list = JsonSerializer.Deserialize<List<VoiceCommand>>(json, JsonOpts);
            return list is { Count: > 0 } ? list : Defaults.ToList();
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
        if (norm.Length == 0 || norm == "unk") return null;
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
