using System.IO;
using Lumina.Library;
using Xunit;

namespace Lumina.Tests;

public class DiskDeleteTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "nova-del-" + Guid.NewGuid().ToString("N"));

    public DiskDeleteTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void MovieInOwnSubfolderDeletesWholeFolderAndExtras()
    {
        var movieDir = Path.Combine(_root, "Inception (2010)");
        Directory.CreateDirectory(movieDir);
        var mkv = Path.Combine(movieDir, "Inception.mkv");
        var srt = Path.Combine(movieDir, "Inception.fa.srt");
        File.WriteAllBytes(mkv, new byte[8]);
        File.WriteAllBytes(srt, new byte[4]);

        var plan = DiskDelete.Plan(new[] { mkv }, new[] { mkv }, new[] { _root });
        Assert.Single(plan.Folders);
        Assert.Equal(Path.GetFullPath(movieDir), plan.Folders[0]);
        Assert.Empty(plan.Files);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(Directory.Exists(movieDir));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void LooseMovieDirectlyInLibraryRootDeletesOnlyFile()
    {
        var mkv1 = Path.Combine(_root, "MovieOne.mkv");
        var mkv2 = Path.Combine(_root, "MovieTwo.mkv");
        File.WriteAllBytes(mkv1, new byte[8]);
        File.WriteAllBytes(mkv2, new byte[8]);

        var plan = DiskDelete.Plan(new[] { mkv1 }, new[] { mkv1, mkv2 }, new[] { _root });
        Assert.Empty(plan.Folders);
        Assert.Single(plan.Files);
        Assert.Equal(Path.GetFullPath(mkv1), plan.Files[0]);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(File.Exists(mkv1));
        Assert.True(File.Exists(mkv2));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void ShowWithSeasonSubfoldersDeletesEntireShowFolder()
    {
        var showDir = Path.Combine(_root, "Arcane");
        var s1Dir = Path.Combine(showDir, "Season 01");
        var s2Dir = Path.Combine(showDir, "Season 02");
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(s2Dir);
        var ep1 = Path.Combine(s1Dir, "Arcane S01E01.mkv");
        var ep2 = Path.Combine(s2Dir, "Arcane S02E01.mkv");
        File.WriteAllBytes(ep1, new byte[8]);
        File.WriteAllBytes(ep2, new byte[8]);

        var plan = DiskDelete.Plan(new[] { ep1, ep2 }, new[] { ep1, ep2 }, new[] { _root });
        Assert.Single(plan.Folders);
        Assert.Equal(Path.GetFullPath(showDir), plan.Folders[0]);
        Assert.Empty(plan.Files);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(Directory.Exists(showDir));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void SharedFolderWithAnotherMovieDeletesOnlyTargetFile()
    {
        var sharedDir = Path.Combine(_root, "Downloads");
        Directory.CreateDirectory(sharedDir);
        var target = Path.Combine(sharedDir, "FilmA.mkv");
        var other = Path.Combine(sharedDir, "FilmB.mkv");
        File.WriteAllBytes(target, new byte[8]);
        File.WriteAllBytes(other, new byte[8]);

        var plan = DiskDelete.Plan(new[] { target }, new[] { target, other }, new[] { _root });
        Assert.Empty(plan.Folders);
        Assert.Single(plan.Files);
        Assert.Equal(Path.GetFullPath(target), plan.Files[0]);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(other));
        Assert.True(Directory.Exists(sharedDir));
    }

    [Fact]
    public void FolderWithHiddenOrUnscannedVideoOnDiskDeletesOnlyTargetFile()
    {
        var dir = Path.Combine(_root, "Action");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "Inception.mkv");
        var hidden = Path.Combine(dir, "HiddenMovie.mkv"); // not passed in allLibraryPaths (e.g. hidden or newly copied)
        File.WriteAllBytes(target, new byte[8]);
        File.WriteAllBytes(hidden, new byte[8]);

        var plan = DiskDelete.Plan(new[] { target }, new[] { target }, new[] { _root });
        Assert.Empty(plan.Folders);
        Assert.Single(plan.Files);
        Assert.Equal(Path.GetFullPath(target), plan.Files[0]);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(hidden));
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void FolderContainingUnrelatedSubfolderDeletesOnlyTargetFile()
    {
        var dir = Path.Combine(_root, "Mixed");
        var otherSub = Path.Combine(dir, "Batman");
        Directory.CreateDirectory(otherSub);
        var target = Path.Combine(dir, "Inception.mkv");
        var nestedOther = Path.Combine(otherSub, "Batman.mkv");
        File.WriteAllBytes(target, new byte[8]);
        File.WriteAllBytes(nestedOther, new byte[8]);

        var plan = DiskDelete.Plan(new[] { target }, new[] { target }, new[] { _root });
        Assert.Empty(plan.Folders);
        Assert.Single(plan.Files);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(nestedOther));
    }

    [Fact]
    public void FolderWithSubsSubfolderStillDeletesCleanlyAsOneFolder()
    {
        var movieDir = Path.Combine(_root, "Dune (2021)");
        var subsDir = Path.Combine(movieDir, "Subs");
        Directory.CreateDirectory(subsDir);
        var mkv = Path.Combine(movieDir, "Dune.mkv");
        var srt = Path.Combine(subsDir, "Dune.fa.srt");
        File.WriteAllBytes(mkv, new byte[8]);
        File.WriteAllBytes(srt, new byte[4]);

        var plan = DiskDelete.Plan(new[] { mkv }, new[] { mkv }, new[] { _root });
        Assert.Single(plan.Folders);
        Assert.Equal(Path.GetFullPath(movieDir), plan.Folders[0]);
        Assert.Empty(plan.Files);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(Directory.Exists(movieDir));
    }

    [Fact]
    public void SeasonFolderNeverDeletesParentContainingHiddenOrOtherShow()
    {
        var showsDir = Path.Combine(_root, "Shows");
        var s1Dir = Path.Combine(showsDir, "Season 01");
        var otherShow = Path.Combine(showsDir, "OtherShow");
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(otherShow);
        var ep1 = Path.Combine(s1Dir, "Arcane S01E01.mkv");
        var otherEp = Path.Combine(otherShow, "Other S01E01.mkv");
        File.WriteAllBytes(ep1, new byte[8]);
        File.WriteAllBytes(otherEp, new byte[8]);

        var plan = DiskDelete.Plan(new[] { ep1 }, new[] { ep1 }, new[] { _root });
        Assert.Single(plan.Folders);
        Assert.Equal(Path.GetFullPath(s1Dir), plan.Folders[0]);
        Assert.Empty(plan.Files);

        var errors = DiskDelete.Execute(plan);
        Assert.Empty(errors);
        Assert.False(Directory.Exists(s1Dir));
        Assert.True(File.Exists(otherEp));
        Assert.True(Directory.Exists(showsDir));
    }
}
