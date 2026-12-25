using System.IO;
using System.Text;
using Lumina.Subtitles;
using Xunit;

namespace Lumina.Tests;

public class SubtitleBidiTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-bidi-" + Guid.NewGuid().ToString("N"));

    public SubtitleBidiTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void DetectsLogicalUnicodePersianDialogue()
    {
        var srt = """
            1
            00:00:01,000 --> 00:00:03,000
            - هی آروم باش!
            - آروم!

            2
            00:00:04,000 --> 00:00:06,000
            حالت خوبه؟
            """;
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectText(srt));
    }

    [Fact]
    public void DetectsLegacyVsFilterPersianDialogue()
    {
        var srt = """
            1
            00:00:01,000 --> 00:00:03,000
            !هی آروم باش -
            !آروم -

            2
            00:00:04,000 --> 00:00:06,000
            حالت خوبه؟ همه چیز مرتبه؟

            3
            00:00:07,000 --> 00:00:09,000
            (صدای باز شدن در)
            """;
        Assert.Equal(SubtitleBidi.Mode.LegacyVsFilter, SubtitleBidi.DetectText(srt));
    }

    [Fact]
    public void LeavesEnglishSubtitlesAlone()
    {
        var srt = """
            1
            00:00:01,000 --> 00:00:03,000
            - Hey, calm down!
            - Calm down!
            """;
        Assert.Equal(SubtitleBidi.Mode.Default, SubtitleBidi.DetectText(srt));
    }

    [Fact]
    public void StripsHtmlAndAssTagsBeforeDetection()
    {
        var srt = """
            1
            00:00:01,000 --> 00:00:03,000
            <i>{\an8}!سلام خوبی</i>
            """;
        Assert.Equal(SubtitleBidi.Mode.LegacyVsFilter, SubtitleBidi.DetectText(srt));
    }

    [Fact]
    public void IgnoresLeadingEllipsisWhenCheckingLegacyPunctuation()
    {
        var srt = """
            1
            00:00:01,000 --> 00:00:03,000
            ...و بعدش رفتیم خونه.
            """;
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectText(srt));
    }

    [Fact]
    public void DetectsMirroredParentheses()
    {
        Assert.Equal(SubtitleBidi.Mode.LegacyVsFilter, SubtitleBidi.DetectText(")صدای در("));
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectText("(صدای در)"));
    }

    [Fact]
    public void DetectsWindows1256EncodedLegacySrtFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = Path.Combine(_dir, "legacy-1256.srt");
        var srt = "1\r\n00:00:01,000 --> 00:00:03,000\r\n!سلام خوبی -\r\n.باشه\r\n";
        File.WriteAllBytes(path, Encoding.GetEncoding(1256).GetBytes(srt));
        Assert.Equal(SubtitleBidi.Mode.LegacyVsFilter, SubtitleBidi.DetectFile(path));
    }

    [Fact]
    public void DetectsEmbeddedTrackByLanguageAndSkipsAss()
    {
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectTrack(null, "subrip", "fa"));
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectTrack(null, "subrip", "per"));
        Assert.Equal(SubtitleBidi.Mode.Default, SubtitleBidi.DetectTrack(null, "ass", "fa"));
        Assert.Equal(SubtitleBidi.Mode.Default, SubtitleBidi.DetectTrack("movie.ass", "ass", "fa"));
        Assert.Equal(SubtitleBidi.Mode.Default, SubtitleBidi.DetectTrack(null, "subrip", "en"));
    }

    [Fact]
    public void UsesUtf8FileOnDisk()
    {
        var path = Path.Combine(_dir, "logical.srt");
        File.WriteAllText(path, "1\r\n00:00:01,000 --> 00:00:03,000\r\n- سلام!\r\n", new UTF8Encoding(false));
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.DetectFile(path));
    }

    [Fact]
    public void ScoresEmbeddedCuesIncrementallyForUntaggedSoftsubs()
    {
        var (r1, leg1, log1) = SubtitleBidi.ScoreText("سلام");
        Assert.Equal(SubtitleBidi.Mode.RtlLogical, SubtitleBidi.Decide(r1, leg1, log1));

        var (r2, leg2, log2) = SubtitleBidi.ScoreText("!هی آروم باش -");
        Assert.Equal(SubtitleBidi.Mode.LegacyVsFilter, SubtitleBidi.Decide(r1 + r2, leg1 + leg2, log1 + log2));

        var (r3, leg3, log3) = SubtitleBidi.ScoreText("Hello world!");
        Assert.Equal(0, r3);
        Assert.Equal(SubtitleBidi.Mode.Default, SubtitleBidi.Decide(r3, leg3, log3));
    }
}
