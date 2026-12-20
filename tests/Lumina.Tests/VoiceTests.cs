using Lumina.Settings;
using Lumina.Voice;
using Xunit;

namespace Lumina.Tests;

public class VoiceTests
{
    [Fact]
    public void VoiceControlIsOffByDefaultAndDefaultsToPushToTalk()
    {
        var enabled = Catalog.Find("voice.enabled");
        var mode = Catalog.Find("voice.mode");
        Assert.NotNull(enabled);
        Assert.NotNull(mode);
        Assert.Equal("false", enabled!.Default);
        Assert.Equal("ptt", mode!.Default);
    }

    [Fact]
    public void DefaultCommandsIncludePauseAndPlayAndRoundTripThroughJson()
    {
        var parsed = VoiceCommands.Parse(null);
        Assert.Contains(parsed, c => c.Phrase == "Pause" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");
        Assert.Contains(parsed, c => c.Phrase == "Play" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");

        var custom = new[]
        {
            new VoiceCommand("Skip", VoiceActionKind.Lumina, "skipfwd", true),
            new VoiceCommand("Quiet", VoiceActionKind.Key, "m", false),
        };
        var json = VoiceCommands.Serialize(custom);
        var back = VoiceCommands.Parse(json);
        Assert.Equal(2, back.Count);
        Assert.Equal(custom[0], back[0]);
        Assert.Equal(custom[1], back[1]);

        // Saved phrases from older builds keep their wake word; it is dropped on load.
        var legacy = VoiceCommands.Serialize(new[]
        {
            new VoiceCommand("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new VoiceCommand("Nova Skip", VoiceActionKind.Lumina, "skipfwd", true),
        });
        var migrated = VoiceCommands.Parse(legacy);
        Assert.Equal(new[] { "Pause", "Skip" }, migrated.Select(c => c.Phrase));
    }

    [Fact]
    public void GrammarAndMatchingUseEnabledCommandsAndIgnoreUnknown()
    {
        var cmds = new[]
        {
            new VoiceCommand("Pause", VoiceActionKind.Key, "SPACE", true),
            new VoiceCommand("Disabled", VoiceActionKind.Key, "m", false),
        };
        var grammar = VoiceCommands.BuildGrammarJson(cmds);
        Assert.Contains("pause", grammar);
        Assert.Contains("[unk]", grammar);
        Assert.DoesNotContain("disabled", grammar);

        Assert.Equal("Pause", VoiceCommands.Match("  pause! ", cmds)?.Phrase);
        Assert.Equal("Pause", VoiceCommands.Match("[unk] pause", cmds)?.Phrase);
        Assert.Equal("Pause", VoiceCommands.Match("pause [unk]", cmds)?.Phrase);
        Assert.Null(VoiceCommands.Match("[unk]", cmds));
        Assert.Null(VoiceCommands.Match("[unk] [unk]", cmds));
        Assert.Null(VoiceCommands.Match("disabled", cmds));
        Assert.Equal("pause", VoiceCommands.ExtractVoskText("""{"text":"pause"}"""));
    }

    [Theory]
    [InlineData(0, 700)]
    [InlineData(50, 220)]
    [InlineData(100, 40)]
    [InlineData(-10, 700)]
    [InlineData(120, 40)]
    public void SensitivityToThresholdMapsRangePredictably(int sensitivity, int expectedThreshold)
    {
        Assert.Equal(expectedThreshold, VoiceService.SensitivityToThreshold(sensitivity));
    }

    [Theory]
    [InlineData("SPACE", 0x20, false, false)]
    [InlineData("ESC", 0x1B, false, false)]
    [InlineData("m", 0x4D, false, false)]
    [InlineData("Ctrl+b", 0x42, true, false)]
    [InlineData("Shift+F5", 0x74, false, true)]
    public void TryParseKeyResolvesVirtualKeyAndModifiers(string keyName, ushort expectedVk, bool expectedCtrl, bool expectedShift)
    {
        Assert.True(VoiceInput.TryParseKey(keyName, out var vk, out var ctrl, out var shift, out _));
        Assert.Equal(expectedVk, vk);
        Assert.Equal(expectedCtrl, ctrl);
        Assert.Equal(expectedShift, shift);
    }

    [Theory]
    [InlineData("lumina", "Pause", "SPACE")]
    [InlineData("vlc", "Volume Up", "Ctrl+UP")]
    [InlineData("mpc-hc", "Fullscreen", "Alt+ENTER")]
    [InlineData("mpc-be", "Mute", "Ctrl+m")]
    [InlineData("potplayer", "Next", "PGDWN")]
    [InlineData("mpv", "Volume Down", "9")]
    [InlineData("mpvnet", "Audio", "SHARP")]
    [InlineData("custom", "Pause", "SPACE")]
    public void PlayerPresetsHaveNoWakeWordAndValidHotkeys(string playerId, string expectedPhrase, string expectedKey)
    {
        var list = VoiceCommands.ForPlayer(playerId);
        Assert.NotEmpty(list);
        Assert.All(list, c =>
        {
            Assert.False(c.Phrase.StartsWith("Nova ", StringComparison.OrdinalIgnoreCase));
            Assert.True(VoiceInput.TryParseKey(c.Target, out _, out _, out _, out _), $"Unparseable key: {c.Target}");
        });
        Assert.Contains(list, c => c.Phrase == expectedPhrase && c.Target == expectedKey);
    }

    [Fact]
    public void AppVoiceCommandsHaveNoWakeWordExcludeLockAndRoundTrip()
    {
        var defaults = VoiceCommands.DefaultAppCommands;
        Assert.Contains(defaults, c => c.Target == "find-subtitles" && c.Phrase == "Find Subtitles");
        Assert.Contains(defaults, c => c.Target == "rescan" && c.Phrase == "Rescan");
        Assert.Contains(defaults, c => c.Target == "app-fullscreen" && c.Phrase == "Show Nova");
        Assert.Contains(defaults, c => c.Target == "continue-watching" && c.Phrase == "Continue Watching");
        Assert.Contains(defaults, c => c.Target == "theme-light" && c.Phrase == "Light Theme");
        Assert.Contains(defaults, c => c.Target == "theme-dark" && c.Phrase == "Dark Theme");
        Assert.Contains(defaults, c => c.Target == "theme-neon" && c.Phrase == "Neon Theme");
        Assert.Contains(defaults, c => c.Target == "nav-home" && c.Phrase == "Show Home");
        Assert.Contains(defaults, c => c.Target == "nav-movies" && c.Phrase == "Show Movies");
        Assert.Contains(defaults, c => c.Target == "nav-shows" && c.Phrase == "Show TV Shows");
        Assert.Contains(defaults, c => c.Target == "nav-unwatched" && c.Phrase == "Show Unwatched");
        Assert.Contains(defaults, c => c.Target == "nav-folders" && c.Phrase == "Show Folders");
        Assert.Contains(defaults, c => c.Target == "nav-playlists" && c.Phrase == "Show Playlist");
        Assert.Contains(defaults, c => c.Target == "nav-settings" && c.Phrase == "Show Settings");
        Assert.Contains(defaults, c => c.Target == "quick-setup" && c.Phrase == "Show Quick Setup");
        Assert.Contains(defaults, c => c.Target == "minimize-app" && c.Phrase == "Hide Nova");
        Assert.DoesNotContain(defaults, c => c.Target == "app-exit-fullscreen");
        Assert.DoesNotContain(defaults, c => c.Target == "show-app");
        Assert.DoesNotContain(defaults, c => c.Target == "stop-playback");
        Assert.DoesNotContain(defaults, c => c.Target.Contains("lock", StringComparison.OrdinalIgnoreCase));
        Assert.All(defaults, c =>
        {
            Assert.Equal(VoiceActionKind.App, c.Kind);
            Assert.False(c.Phrase.StartsWith("Nova ", StringComparison.OrdinalIgnoreCase));
        });

        var edited = defaults.Select(c => c.Target == "rescan" ? c with { Phrase = "Scan Now", Enabled = false } : c).ToList();
        var back = VoiceCommands.ParseApp(VoiceCommands.Serialize(edited));
        var scan = Assert.Single(back, c => c.Target == "rescan");
        Assert.Equal("Scan Now", scan.Phrase);
        Assert.False(scan.Enabled);

        var legacy = VoiceCommands.Serialize(new[]
        {
            new VoiceCommand("App Fullscreen", VoiceActionKind.App, "app-fullscreen", true),
            new VoiceCommand("Minimize", VoiceActionKind.App, "minimize-app", true),
            new VoiceCommand("Open Shows", VoiceActionKind.App, "nav-shows", true),
        });
        var migrated = VoiceCommands.ParseApp(legacy);
        Assert.Equal("Show Nova", Assert.Single(migrated, c => c.Target == "app-fullscreen").Phrase);
        Assert.Equal("Hide Nova", Assert.Single(migrated, c => c.Target == "minimize-app").Phrase);
        Assert.Equal("Show TV Shows", Assert.Single(migrated, c => c.Target == "nav-shows").Phrase);
    }
}
