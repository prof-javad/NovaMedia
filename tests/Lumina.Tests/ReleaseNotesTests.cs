using Lumina.Updates;
using Xunit;

namespace Lumina.Tests;

public class ReleaseNotesTests
{
    [Fact]
    public void ParsesChangelogSectionsAndBoldLeads()
    {
        var md = """
            ### Added
            - **Smart subtitles**: Detects Persian RTL automatically.
            - **Update badge** — Highlights the menu button.

            ### Improved
            - **Faster loading**: Decodes posters asynchronously.

            ### Fixed
            - **Hover crash**: Fixed `Run` inside hyperlinks.
            """;

        var sections = ReleaseNotes.Parse(md);
        Assert.Equal(3, sections.Count);

        Assert.Equal("new", sections[0].Kind);
        Assert.Equal("New", sections[0].Title);
        Assert.Equal(2, sections[0].Items.Count);
        Assert.Equal("Smart subtitles", sections[0].Items[0].Lead);
        Assert.Equal("Detects Persian RTL automatically.", sections[0].Items[0].Detail);
        Assert.Equal("Update badge", sections[0].Items[1].Lead);

        Assert.Equal("improved", sections[1].Kind);
        Assert.Equal("Improved", sections[1].Title);
        Assert.Single(sections[1].Items);

        Assert.Equal("fixed", sections[2].Kind);
        Assert.Equal("Fixed", sections[2].Title);
        Assert.Equal("Fixed Run inside hyperlinks.", sections[2].Items[0].Detail);
    }

    [Fact]
    public void EmptyNotesReturnNoSections()
    {
        Assert.Empty(ReleaseNotes.Parse(""));
        Assert.Empty(ReleaseNotes.Parse("   \n\t  "));
        Assert.Empty(ReleaseNotes.Parse(null));
    }

    [Fact]
    public void FormatsDownloadSizes()
    {
        Assert.Equal("", ReleaseNotes.FormatSize(0));
        Assert.Equal("512 KB", ReleaseNotes.FormatSize(512 * 1024));
        Assert.Equal("139.5 MB", ReleaseNotes.FormatSize((long)(139.5 * 1024 * 1024)));
    }

    [Fact]
    public void RoundTripsValidUpdateInfoAndRejectsHttp()
    {
        var sha = new string('a', 64);
        var info = new UpdateInfo("2.1.0", new Uri("https://github.com/prof-javad/NovaMedia/releases/download/v2.1.0/setup.exe"), sha, 123456, "### Fixed\n- Bug");
        var json = ReleaseNotes.Serialize(info);
        var restored = ReleaseNotes.Deserialize(json);

        Assert.NotNull(restored);
        Assert.Equal("2.1.0", restored!.Version);
        Assert.Equal(info.Download, restored.Download);
        Assert.Equal(sha, restored.Sha256);
        Assert.Equal(123456, restored.Size);
        Assert.Equal(info.Notes, restored.Notes);

        var insecure = json.Replace("https://", "http://");
        Assert.Null(ReleaseNotes.Deserialize(insecure));
        Assert.Null(ReleaseNotes.Deserialize("not json"));
    }
}
