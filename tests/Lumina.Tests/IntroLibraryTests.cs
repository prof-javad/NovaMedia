using System.IO;
using Lumina.Settings;
using Xunit;

namespace Lumina.Tests;

public class IntroLibraryTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "nova-intro-" + Guid.NewGuid().ToString("N"));
    readonly string _builtin;
    readonly string _custom;
    readonly string _external;

    public IntroLibraryTests()
    {
        _builtin = Path.Combine(_root, "builtin");
        _custom = Path.Combine(_root, "custom");
        _external = Path.Combine(_root, "external");
        Directory.CreateDirectory(_builtin);
        Directory.CreateDirectory(_custom);
        Directory.CreateDirectory(_external);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void FormatLabelHandlesLowercaseAndMixedCaseNames()
    {
        Assert.Equal("Star Wars", IntroLibrary.FormatLabel("star wars.webm"));
        Assert.Equal("The Witcher", IntroLibrary.FormatLabel("The Witcher.mp4"));
        Assert.Equal("Wednesday", IntroLibrary.FormatLabel("Wednesday.webm"));
        Assert.Equal("My Custom Intro", IntroLibrary.FormatLabel("my_custom-intro.mp4"));
    }

    [Fact]
    public void ListsBuiltinAndCustomIntrosAndResolvesWithFallback()
    {
        File.WriteAllBytes(Path.Combine(_builtin, "star wars.webm"), new byte[4]);
        File.WriteAllBytes(Path.Combine(_builtin, "The Witcher.mp4"), new byte[4]);
        File.WriteAllBytes(Path.Combine(_builtin, "ignore.txt"), new byte[4]);
        File.WriteAllBytes(Path.Combine(_custom, "my clip.mp4"), new byte[4]);

        var list = IntroLibrary.ListAll(_builtin, _custom);
        Assert.Equal(3, list.Count);
        Assert.Equal(2, list.Count(x => !x.IsCustom));
        Assert.Single(list, x => x.IsCustom && x.Label == "My Clip");

        var chosen = IntroLibrary.Resolve("builtin:The Witcher.mp4", _builtin, _custom);
        Assert.NotNull(chosen);
        Assert.Equal("The Witcher", chosen!.Label);

        var custom = IntroLibrary.Resolve("custom:my clip.mp4", _builtin, _custom);
        Assert.NotNull(custom);
        Assert.True(custom!.IsCustom);

        // Missing/empty ID falls back safely to the first built-in video when the default file is absent
        var fallback = IntroLibrary.Resolve("custom:deleted.mp4", _builtin, _custom);
        Assert.NotNull(fallback);
        Assert.False(fallback!.IsCustom);

        // When Nova Media.mp4 is present, empty/missing selection prefers it as the default built-in intro,
        // while an explicit existing selection (e.g. Wednesday.webm) is still preserved.
        File.WriteAllBytes(Path.Combine(_builtin, "Wednesday.webm"), new byte[4]);
        File.WriteAllBytes(Path.Combine(_builtin, "Nova Media.mp4"), new byte[4]);
        var def = IntroLibrary.Resolve("", _builtin, _custom);
        Assert.NotNull(def);
        Assert.Equal("builtin:Nova Media.mp4", def!.Id);
        Assert.Equal("Nova Media", def.Label);

        var kept = IntroLibrary.Resolve("builtin:Wednesday.webm", _builtin, _custom);
        Assert.NotNull(kept);
        Assert.Equal("builtin:Wednesday.webm", kept!.Id);
    }

    [Fact]
    public void AddAndRemoveCustomIntroNeverTouchesBuiltinFiles()
    {
        var builtIn = Path.Combine(_builtin, "The Witcher.mp4");
        File.WriteAllBytes(builtIn, new byte[4]);

        var src = Path.Combine(_external, "cool intro.mp4");
        File.WriteAllBytes(src, new byte[12]);

        var first = IntroLibrary.AddCustom(src, _custom);
        var second = IntroLibrary.AddCustom(src, _custom);
        Assert.True(File.Exists(first.Path));
        Assert.True(File.Exists(second.Path));
        Assert.NotEqual(first.Id, second.Id);

        // Cannot delete a built-in intro
        Assert.False(IntroLibrary.RemoveCustom("builtin:The Witcher.mp4", _custom));
        Assert.True(File.Exists(builtIn));

        Assert.True(IntroLibrary.RemoveCustom(first.Id, _custom));
        Assert.False(File.Exists(first.Path));
        Assert.True(File.Exists(second.Path));
    }
}
