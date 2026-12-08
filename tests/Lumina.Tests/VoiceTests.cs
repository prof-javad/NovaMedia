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
    public void DefaultCommandsIncludeNoraPauseAndPlayAndRoundTripThroughJson()
    {
        var parsed = VoiceCommands.Parse(null);
        Assert.Contains(parsed, c => c.Phrase == "Nora Pause" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");
        Assert.Contains(parsed, c => c.Phrase == "Nora Play" && c.Kind == VoiceActionKind.Key && c.Target == "SPACE");

        var custom = new[]
        {
            new VoiceCommand("Nora Skip", VoiceActionKind.Lumina, "skipfwd", true),
            new VoiceCommand("Nora Quiet", VoiceActionKind.Key, "m", false),
        };
        var json = VoiceCommands.Serialize(custom);
        var back = VoiceCommands.Parse(json);
        Assert.Equal(2, back.Count);
        Assert.Equal(custom[0], back[0]);
        Assert.Equal(custom[1], back[1]);
    }

    [Fact]
    public void GrammarAndMatchingUseEnabledCommandsAndIgnoreUnknown()
    {
        var cmds = new[]
        {
            new VoiceCommand("Nora Pause", VoiceActionKind.Key, "SPACE", true),
            new VoiceCommand("Nora Disabled", VoiceActionKind.Key, "m", false),
        };
        var grammar = VoiceCommands.BuildGrammarJson(cmds);
        Assert.Contains("nora pause", grammar);
        Assert.Contains("[unk]", grammar);
        Assert.DoesNotContain("nora disabled", grammar);

        Assert.Equal("Nora Pause", VoiceCommands.Match("  nora, pause! ", cmds)?.Phrase);
        Assert.Null(VoiceCommands.Match("[unk]", cmds));
        Assert.Null(VoiceCommands.Match("nora disabled", cmds));
        Assert.Equal("nora pause", VoiceCommands.ExtractVoskText("""{"text":"nora pause"}"""));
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
    [InlineData("lumina", "Nora Pause", "SPACE")]
    [InlineData("vlc", "Nora Volume Up", "Ctrl+UP")]
    [InlineData("mpc-hc", "Nora Fullscreen", "Alt+ENTER")]
    [InlineData("mpc-be", "Nora Mute", "Ctrl+m")]
    [InlineData("potplayer", "Nora Next", "PGDWN")]
    [InlineData("mpv", "Nora Volume Down", "9")]
    [InlineData("mpvnet", "Nora Audio", "SHARP")]
    [InlineData("custom", "Nora Pause", "SPACE")]
    public void PlayerPresetsStartWithNoraAndHaveValidHotkeys(string playerId, string expectedPhrase, string expectedKey)
    {
        var list = VoiceCommands.ForPlayer(playerId);
        Assert.NotEmpty(list);
        Assert.All(list, c =>
        {
            Assert.StartsWith("Nora ", c.Phrase);
            Assert.True(VoiceInput.TryParseKey(c.Target, out _, out _, out _, out _), $"Unparseable key: {c.Target}");
        });
        Assert.Contains(list, c => c.Phrase == expectedPhrase && c.Target == expectedKey);
    }

    [Fact]
    public void AppVoiceCommandsStartWithNoraExcludeLockAndRoundTrip()
    {
        var defaults = VoiceCommands.DefaultAppCommands;
        Assert.Contains(defaults, c => c.Target == "find-subtitles" && c.Phrase == "Nora Find Subtitles");
        Assert.Contains(defaults, c => c.Target == "rescan" && c.Phrase == "Nora Rescan");
        Assert.Contains(defaults, c => c.Target == "app-fullscreen" && c.Phrase == "Nora App Fullscreen");
        Assert.Contains(defaults, c => c.Target == "continue-watching" && c.Phrase == "Nora Continue Watching");
        Assert.Contains(defaults, c => c.Target == "theme-light" && c.Phrase == "Nora Light");
        Assert.Contains(defaults, c => c.Target == "theme-dark" && c.Phrase == "Nora Dark");
        Assert.Contains(defaults, c => c.Target == "theme-neon" && c.Phrase == "Nora Neon");
        Assert.DoesNotContain(defaults, c => c.Target.Contains("lock", StringComparison.OrdinalIgnoreCase));
        Assert.All(defaults, c =>
        {
            Assert.Equal(VoiceActionKind.App, c.Kind);
            Assert.StartsWith("Nora ", c.Phrase);
        });

        var edited = defaults.Select(c => c.Target == "rescan" ? c with { Phrase = "Nora Scan Now", Enabled = false } : c).ToList();
        var back = VoiceCommands.ParseApp(VoiceCommands.Serialize(edited));
        var scan = Assert.Single(back, c => c.Target == "rescan");
        Assert.Equal("Nora Scan Now", scan.Phrase);
        Assert.False(scan.Enabled);
    }
}
