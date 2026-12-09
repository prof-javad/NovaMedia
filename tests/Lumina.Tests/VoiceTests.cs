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
    public void DefaultCommandsIncludeNovaPauseAndPlayAndRoundTripThroughJson()
    {
        var parsed = VoiceCommands.Parse(null);
        Assert.Contains(parsed, c => c.Phrase == "Nova Pause" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");
        Assert.Contains(parsed, c => c.Phrase == "Nova Play" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");

        var custom = new[]
        {
            new VoiceCommand("Nova Skip", VoiceActionKind.Lumina, "skipfwd", true),
            new VoiceCommand("Nova Quiet", VoiceActionKind.Key, "m", false),
        };
        var json = VoiceCommands.Serialize(custom);
        var back = VoiceCommands.Parse(json);
        Assert.Equal(2, back.Count);
        Assert.Equal(custom[0], back[0]);
        Assert.Equal(custom[1], back[1]);

        var legacy = VoiceCommands.Serialize(new[] { new VoiceCommand("Nora Pause", VoiceActionKind.Key, "SPACE", true) });
        Assert.Equal("Nova Pause", Assert.Single(VoiceCommands.Parse(legacy)).Phrase);
    }

    [Fact]
    public void GrammarAndMatchingUseEnabledCommandsAndIgnoreUnknown()
    {
        var cmds = new[]
        {
            new VoiceCommand("Nova Pause", VoiceActionKind.Key, "SPACE", true),
            new VoiceCommand("Nova Disabled", VoiceActionKind.Key, "m", false),
        };
        var grammar = VoiceCommands.BuildGrammarJson(cmds);
        Assert.Contains("nova pause", grammar);
        Assert.Contains("[unk]", grammar);
        Assert.DoesNotContain("nova disabled", grammar);

        Assert.Equal("Nova Pause", VoiceCommands.Match("  nova, pause! ", cmds)?.Phrase);
        Assert.Null(VoiceCommands.Match("[unk]", cmds));
        Assert.Null(VoiceCommands.Match("nova disabled", cmds));
        Assert.Equal("nova pause", VoiceCommands.ExtractVoskText("""{"text":"nova pause"}"""));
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
    [InlineData("lumina", "Nova Pause", "SPACE")]
    [InlineData("vlc", "Nova Volume Up", "Ctrl+UP")]
    [InlineData("mpc-hc", "Nova Fullscreen", "Alt+ENTER")]
    [InlineData("mpc-be", "Nova Mute", "Ctrl+m")]
    [InlineData("potplayer", "Nova Next", "PGDWN")]
    [InlineData("mpv", "Nova Volume Down", "9")]
    [InlineData("mpvnet", "Nova Audio", "SHARP")]
    [InlineData("custom", "Nova Pause", "SPACE")]
    public void PlayerPresetsStartWithNovaAndHaveValidHotkeys(string playerId, string expectedPhrase, string expectedKey)
    {
        var list = VoiceCommands.ForPlayer(playerId);
        Assert.NotEmpty(list);
        Assert.All(list, c =>
        {
            Assert.StartsWith("Nova ", c.Phrase);
            Assert.True(VoiceInput.TryParseKey(c.Target, out _, out _, out _, out _), $"Unparseable key: {c.Target}");
        });
        Assert.Contains(list, c => c.Phrase == expectedPhrase && c.Target == expectedKey);
    }

    [Fact]
    public void AppVoiceCommandsStartWithNovaExcludeLockAndRoundTrip()
    {
        var defaults = VoiceCommands.DefaultAppCommands;
        Assert.Contains(defaults, c => c.Target == "find-subtitles" && c.Phrase == "Nova Find Subtitles");
        Assert.Contains(defaults, c => c.Target == "rescan" && c.Phrase == "Nova Rescan");
        Assert.Contains(defaults, c => c.Target == "app-fullscreen" && c.Phrase == "Nova App Fullscreen");
        Assert.Contains(defaults, c => c.Target == "continue-watching" && c.Phrase == "Nova Continue Watching");
        Assert.Contains(defaults, c => c.Target == "theme-light" && c.Phrase == "Nova Light");
        Assert.Contains(defaults, c => c.Target == "theme-dark" && c.Phrase == "Nova Dark");
        Assert.Contains(defaults, c => c.Target == "theme-neon" && c.Phrase == "Nova Neon");
        Assert.DoesNotContain(defaults, c => c.Target.Contains("lock", StringComparison.OrdinalIgnoreCase));
        Assert.All(defaults, c =>
        {
            Assert.Equal(VoiceActionKind.App, c.Kind);
            Assert.StartsWith("Nova ", c.Phrase);
        });

        var edited = defaults.Select(c => c.Target == "rescan" ? c with { Phrase = "Nova Scan Now", Enabled = false } : c).ToList();
        var back = VoiceCommands.ParseApp(VoiceCommands.Serialize(edited));
        var scan = Assert.Single(back, c => c.Target == "rescan");
        Assert.Equal("Nova Scan Now", scan.Phrase);
        Assert.False(scan.Enabled);
    }
}
