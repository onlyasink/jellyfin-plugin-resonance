using Jellyfin.Plugin.Resonance.Import;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class TextMatchTests
{
    [Theory]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("The Beatles", "beatles")]
    [InlineData("Simon & Garfunkel", "simon and garfunkel")]
    [InlineData("Don’t Stop Me Now", "dont stop me now")]
    public void Normalize_FoldsAccentsCaseAndPunctuation(string input, string expected)
        => Assert.Equal(expected, TextMatch.Normalize(input));

    [Theory]
    [InlineData("Here Comes the Sun (Remastered 2009)", "here comes the sun")]
    [InlineData("Get Lucky (feat. Pharrell Williams)", "get lucky")]
    [InlineData("Stay With Me - 2014 Remaster", "stay with me")]
    [InlineData("Song ft. Somebody", "song")]
    public void CoreTitle_StripsDecorations(string input, string expected)
        => Assert.Equal(expected, TextMatch.CoreTitle(input));

    [Fact]
    public void SplitArtists_HandlesCommonSeparators()
        => Assert.Equal(new[] { "daft punk", "pharrell williams", "nile rodgers" }, TextMatch.SplitArtists("Daft Punk feat. Pharrell Williams & Nile Rodgers"));

    [Fact]
    public void SuspectVersions_AreDetected()
    {
        Assert.True(TextMatch.IsSuspectVersion("Bohemian Rhapsody", "Bohemian Rhapsody (Karaoke Version)"));
        Assert.False(TextMatch.IsSuspectVersion("Bohemian Rhapsody (Karaoke)", "Bohemian Rhapsody (Karaoke Version)"));
    }

    [Fact]
    public void Similarity_IsOneForEqualAndLowForDifferent()
    {
        Assert.Equal(1.0, TextMatch.Similarity("one more time", "one more time"), 3);
        Assert.True(TextMatch.Similarity("one more time", "harder better faster stronger") < 0.5);
    }

    [Fact]
    public void SafeFileName_RemovesInvalidCharacters()
    {
        var name = TextMatch.SafeFileName("AC/DC: Back in Black?");
        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain('?', name);
        Assert.Equal("Unknown", TextMatch.SafeFileName("  "));
    }
}

public class TrackMatcherScoreTests
{
    private static TrackInfo Candidate(string title, string artist, int? duration, string? videoType = "MUSIC_VIDEO_TYPE_ATV")
        => new() { Title = title, Artists = new() { new ArtistRef { Name = artist } }, Duration = duration, VideoType = videoType, VideoId = "abcdefghijk" };

    private static readonly SourceTrack Source = new() { Title = "Get Lucky", Artists = new() { "Daft Punk" }, Duration = 248 };

    [Fact]
    public void ExactMatch_ScoresHigh()
        => Assert.True(TrackMatcher.Score(Source, Candidate("Get Lucky (feat. Pharrell Williams & Nile Rodgers)", "Daft Punk", 248)) >= 90);

    [Fact]
    public void WrongArtist_ScoresLow()
        => Assert.True(TrackMatcher.Score(Source, Candidate("Get Lucky", "Some Cover Band", 250)) < 62);

    [Fact]
    public void KaraokeVersion_IsPenalised()
    {
        var real = TrackMatcher.Score(Source, Candidate("Get Lucky", "Daft Punk", 248));
        var karaoke = TrackMatcher.Score(Source, Candidate("Get Lucky (Karaoke Version)", "Daft Punk", 248));
        Assert.True(real - karaoke >= 30);
    }

    [Fact]
    public void DurationMismatch_LowersScore()
        => Assert.True(TrackMatcher.Score(Source, Candidate("Get Lucky", "Daft Punk", 248)) > TrackMatcher.Score(Source, Candidate("Get Lucky", "Daft Punk", 369)));

    [Fact]
    public void ArtistInVideoTitle_IsRecognised()
        => Assert.True(TrackMatcher.Score(Source, Candidate("Daft Punk - Get Lucky (Official Audio)", "DaftPunkVEVO", 248, "MUSIC_VIDEO_TYPE_OMV")) >= 62);
}

public class PlaylistAlgorithmTests
{
    private static TrackInfo T(string artist, string title) => new() { Title = title, Artists = new() { new ArtistRef { Name = artist } }, VideoId = (artist + title).PadRight(11, 'x')[..11] };

    [Fact]
    public void Interleave_TakesTurns()
    {
        var a = new List<TrackInfo> { T("A", "1"), T("A", "2"), T("A", "3") };
        var b = new List<TrackInfo> { T("B", "1") };
        var r = PlaylistService.Interleave(new[] { a, b });
        Assert.Equal(new[] { "A1", "B1", "A2", "A3" }, r.Select(t => t.Artists[0].Name + t.Title));
    }

    [Fact]
    public void SmartShuffle_KeepsAllTracksAndAvoidsRepeats()
    {
        var tracks = new List<TrackInfo>();
        foreach (var artist in new[] { "A", "B", "C" })
        {
            for (var i = 0; i < 5; i++)
            {
                tracks.Add(T(artist, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        var r = PlaylistService.SmartShuffle(tracks, new Random(42));
        Assert.Equal(tracks.Count, r.Count);
        Assert.Equal(tracks.ToHashSet(), r.ToHashSet());
        var repeats = r.Zip(r.Skip(1)).Count(p => p.First.Artists[0].Name == p.Second.Artists[0].Name);
        Assert.True(repeats <= 2, $"too many back-to-back repeats: {repeats}");
    }

    [Fact]
    public void Dedupe_IgnoresVersionDecorations()
    {
        var r = PlaylistService.Dedupe(new[] { T("Queen", "Bohemian Rhapsody"), T("Queen", "Bohemian Rhapsody (Remastered 2011)"), T("Queen", "Somebody to Love") });
        Assert.Equal(2, r.Count);
    }
}

public class TitleWithWordWithTests
{
    [Theory]
    [InlineData("Dancing with a Stranger", "dancing with a stranger")]
    [InlineData("Stay With Me", "stay with me")]
    public void CoreTitle_KeepsWithInTitles(string input, string expected)
        => Assert.Equal(expected, TextMatch.CoreTitle(input));
}
