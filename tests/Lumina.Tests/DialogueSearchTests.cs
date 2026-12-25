using System.IO;
using System.Text;
using Lumina.Subtitles;
using Xunit;

namespace Lumina.Tests;

public class DialogueSearchTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-dialogue-" + Guid.NewGuid().ToString("N"));

    public DialogueSearchTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void ParsesSrtCuesAndStripsMarkup()
    {
        var cues = DialogueSearch.Parse("""
            1
            00:00:01,000 --> 00:00:03,500
            - <i>Hey, calm down!</i>
            - Calm down!

            2
            01:02:03,250 --> 01:02:05,000
            {\an8}We &amp; they knew.
            """);
        Assert.Equal(2, cues.Count);
        Assert.Equal(1.0, cues[0].Start);
        Assert.Equal(3.5, cues[0].End);
        Assert.Equal("- Hey, calm down! - Calm down!", cues[0].Text);
        Assert.Equal(3723.25, cues[1].Start);
        Assert.Equal("We & they knew.", cues[1].Text);
    }

    [Fact]
    public void ParsesWebVttWithIdentifiersAndHeaderBlocks()
    {
        var cues = DialogueSearch.Parse("""
            WEBVTT

            NOTE
            a comment, not dialogue

            intro-line
            00:04.000 --> 00:06.000 align:center
            <v Speaker>Hello there.</v>

            00:07.500 --> 00:09.000
            General Kenobi.
            """);
        Assert.Equal(2, cues.Count);
        Assert.Equal(4.0, cues[0].Start);
        Assert.Equal("Hello there.", cues[0].Text);
        Assert.Equal(7.5, cues[1].Start);
    }

    [Fact]
    public void ParsesAssUsingTheDeclaredFormatAndKeepsCommasInText()
    {
        var cues = DialogueSearch.Parse("""
            [Script Info]
            Title: test

            [Events]
            Format: Layer, Start, End, Style, Text
            Dialogue: 0,0:00:10.50,0:00:12.00,Default,{\pos(960,900)}Wait, what?\NReally?
            Comment: 0,0:00:13.00,0:00:14.00,Default,not dialogue
            """);
        var cue = Assert.Single(cues);
        Assert.Equal(10.5, cue.Start);
        Assert.Equal(12.0, cue.End);
        Assert.Equal("Wait, what? Really?", cue.Text);
    }

    [Fact]
    public void SearchIsCaseInsensitiveAndNeedsAQuery()
    {
        var cues = DialogueSearch.Parse("""
            1
            00:00:01,000 --> 00:00:02,000
            May the Force be with you.

            2
            00:00:03,000 --> 00:00:04,000
            I have a bad feeling about this.
            """);
        Assert.Single(DialogueSearch.Search(cues, "FORCE"));
        Assert.Single(DialogueSearch.Search(cues, "bad feeling"));
        Assert.Empty(DialogueSearch.Search(cues, ""));
        Assert.Empty(DialogueSearch.Search(cues, "   "));
        Assert.Empty(DialogueSearch.Search(cues, "not in the film"));
    }

    [Fact]
    public void SearchFoldsPersianAndArabicLetterVariants()
    {
        // File written with Arabic ي/ك and a zero-width non-joiner; query typed with Persian ی/ک and a space.
        var cues = DialogueSearch.Parse("""
            1
            00:00:01,000 --> 00:00:03,000
            - هي آروم باش، مي‌خوام يه چيزي بگم
            """);
        Assert.Single(DialogueSearch.Search(cues, "می خوام"));
        Assert.Single(DialogueSearch.Search(cues, "یه چیزی"));
        Assert.Single(DialogueSearch.Search(cues, "هي"));
    }

    [Fact]
    public void ParsesLegacyWindows1256File()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = Path.Combine(_dir, "movie.fa.srt");
        File.WriteAllBytes(path, Encoding.GetEncoding(1256).GetBytes(
            "1\r\n00:00:05,000 --> 00:00:07,000\r\nسلام، حالت خوبه؟\r\n"));
        var cue = Assert.Single(DialogueSearch.ParseFile(path));
        Assert.Equal(5.0, cue.Start);
        Assert.Contains("سلام", cue.Text);
    }

    [Fact]
    public void EmptyAndGarbageTextParseToNoCues()
    {
        Assert.Empty(DialogueSearch.Parse(null));
        Assert.Empty(DialogueSearch.Parse(""));
        Assert.Empty(DialogueSearch.Parse("just some text\nwith no timings\n"));
    }
}
