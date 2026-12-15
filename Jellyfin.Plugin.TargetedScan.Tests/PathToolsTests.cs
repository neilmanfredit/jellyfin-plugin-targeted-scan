using Jellyfin.Plugin.TargetedScan.Core;
using Xunit;

namespace Jellyfin.Plugin.TargetedScan.Tests;

public class PathToolsTests
{
    [Theory]
    [InlineData("/movies/", "/movies")]
    [InlineData("  /movies//Film (2025)/  ", "/movies/Film (2025)")]
    [InlineData("/", "/")]
    [InlineData("", "")]
    [InlineData(@"D:\Media\Movies\", @"D:\Media\Movies")]
    [InlineData(@"D:\", @"D:\")]
    public void Normalize(string input, string expected) => Assert.Equal(expected, PathTools.Normalize(input));

    [Theory]
    [InlineData("/tv/Show/S01E01.mkv", "/tv", true)]
    [InlineData("/tv", "/tv/", true)]
    [InlineData("/tv2/Show", "/tv", false)]
    [InlineData("/tvshows", "/tv", false)]
    [InlineData("/anything", "/", true)]
    [InlineData("/tv", "", false)]
    public void IsSameOrUnder(string path, string root, bool expected) =>
        Assert.Equal(expected, PathTools.IsSameOrUnder(path, root));

    [Fact]
    public void ParseMappings_AcceptsBothSeparators_SkipsCommentsAndJunk()
    {
        var m = PathTools.ParseMappings("# comment\n/tv/ => /mnt/media/tv/\n\n/tv2|/mnt/archive/tv\nnonsense\n => /x\n");
        Assert.Equal(2, m.Count);
        Assert.Equal(new PathMapping("/tv", "/mnt/media/tv"), m[0]);
        Assert.Equal(new PathMapping("/tv2", "/mnt/archive/tv"), m[1]);
    }

    [Fact]
    public void ParseMappings_HandlesWindowsLineEndings()
    {
        var m = PathTools.ParseMappings("/a => /b\r\n/c => /d\r\n");
        Assert.Equal(2, m.Count);
        Assert.Equal("/b", m[0].To);
    }

    [Theory]
    [InlineData("/tv/Show/S01E01.mkv", "/mnt/media/tv/Show/S01E01.mkv")]
    [InlineData("/tv2/Show/S01E01.mkv", "/mnt/archive/tv/Show/S01E01.mkv")]
    [InlineData("/tv", "/mnt/media/tv")]
    [InlineData("/tvx/Show", "/tvx/Show")]
    [InlineData("/movies/Film/Film.mkv", "/movies/Film/Film.mkv")]
    public void ApplyMappings_SegmentSafe(string input, string expected)
    {
        var m = PathTools.ParseMappings("/tv => /mnt/media/tv\n/tv2 => /mnt/archive/tv");
        Assert.Equal(expected, PathTools.ApplyMappings(input, m));
    }

    [Fact]
    public void ApplyMappings_LongestPrefixWins()
    {
        var m = PathTools.ParseMappings("/media => /a\n/media/tv => /b");
        Assert.Equal("/b/Show", PathTools.ApplyMappings("/media/tv/Show", m));
        Assert.Equal("/a/movies/F", PathTools.ApplyMappings("/media/movies/F", m));
    }

    [Theory]
    [InlineData("/movies/Film (2025)/Film.mkv", "/movies", "/movies/Film (2025)")]
    [InlineData("/movies/Film.mkv", "/movies", "/movies/Film.mkv")]
    [InlineData("/movies", "/movies", null)]
    [InlineData("/other/Film", "/movies", null)]
    [InlineData("/Film/x", "/", "/Film")]
    public void ChildUnder(string path, string root, string? expected) =>
        Assert.Equal(expected, PathTools.ChildUnder(path, root));

    [Fact]
    public void SelfAndAncestors_WalksToRoot()
    {
        Assert.Equal(
            new[] { "/a/b/c.mkv", "/a/b", "/a", "/" },
            PathTools.SelfAndAncestors("/a/b/c.mkv").ToArray());
    }

    [Fact]
    public void SelfAndAncestors_Windows()
    {
        Assert.Equal(
            new[] { @"D:\M\F\f.mkv", @"D:\M\F", @"D:\M", @"D:\" },
            PathTools.SelfAndAncestors(@"D:\M\F\f.mkv").ToArray());
    }

    [Fact]
    public void FindLibraryRoot_PicksLongestContainingLocation()
    {
        var locs = new[] { "/mnt/media", "/mnt/media/movies/", "/mnt/movies4k" };
        Assert.Equal("/mnt/media/movies", PathTools.FindLibraryRoot("/mnt/media/movies/F (2025)/f.mkv", locs));
        Assert.Equal("/mnt/media", PathTools.FindLibraryRoot("/mnt/media/tv/S", locs));
        Assert.Null(PathTools.FindLibraryRoot("/mnt/movies4kx/F", locs));
    }

    [Theory]
    [InlineData("/movies/Film (2025)/Film.mkv", true)]
    [InlineData(@"D:\Media\Film\f.mkv", true)]
    [InlineData(@"\\nas\media\Film", true)]
    [InlineData("/movies/../etc/passwd", false)]
    [InlineData("/movies/./Film", false)]
    [InlineData(@"D:\Media\..\Windows", false)]
    [InlineData("movies/Film", false)]
    [InlineData("", false)]
    [InlineData("/movies/Film\n.mkv", false)]
    [InlineData("/movies/Fi\u0000lm", false)]
    [InlineData("/movies/Film...(2025)/f.mkv", true)]
    public void IsAcceptable(string path, bool expected) => Assert.Equal(expected, PathTools.IsAcceptable(path));

    [Fact]
    public void IsAcceptable_RejectsVeryLongPaths() =>
        Assert.False(PathTools.IsAcceptable("/" + new string('a', 5000)));

    [Theory]
    [InlineData(@"c:\movies\Film", @"C:\Movies", true)]
    [InlineData(@"\\NAS\Media\x", @"\\nas\media", true)]
    [InlineData("/Movies/Film", "/movies", false)]
    public void IsSameOrUnder_CaseRules(string path, string root, bool expected) =>
        Assert.Equal(expected, PathTools.IsSameOrUnder(path, root));

    [Fact]
    public void ApplyMappings_MixedSeparatorsAndWhitespace()
    {
        var m = PathTools.ParseMappings("  /tv/  =>  /mnt/media/tv/  ");
        Assert.Equal("/mnt/media/tv/Show/S01E01.mkv", PathTools.ApplyMappings("/tv//Show/S01E01.mkv", m));
    }
}
