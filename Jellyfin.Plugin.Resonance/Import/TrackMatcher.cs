using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Import;

/// <summary>A track described by an external source (Spotify, Apple Music, a text file ...).</summary>
public sealed class SourceTrack
{
    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the artists.</summary>
    public List<string> Artists { get; set; } = new();

    /// <summary>Gets or sets the album.</summary>
    public string? Album { get; set; }

    /// <summary>Gets or sets the duration in seconds.</summary>
    public int? Duration { get; set; }

    /// <summary>Gets or sets the ISRC.</summary>
    public string? Isrc { get; set; }

    /// <summary>Gets or sets a YouTube video id when the source already identifies one.</summary>
    public string? VideoId { get; set; }

    /// <summary>Gets or sets a Jellyfin item id when the source already identifies one (M3U of local files).</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets a display string.</summary>
    public string Display => (Artists.Count > 0 ? string.Join(", ", Artists) + " - " : string.Empty) + Title;
}

/// <summary>Result of matching one source track.</summary>
public sealed class MatchResult
{
    /// <summary>Gets or sets the status: "local", "stream" or "missing".</summary>
    public string Status { get; set; } = "missing";

    /// <summary>Gets or sets the score (0-100).</summary>
    public int Score { get; set; }

    /// <summary>Gets or sets the chosen track.</summary>
    public TrackInfo? Track { get; set; }

    /// <summary>Gets or sets alternative candidates (for manual fixing).</summary>
    public List<TrackInfo> Candidates { get; set; } = new();
}

/// <summary>Matches external track descriptions to local library items or YouTube Music tracks.</summary>
public sealed class TrackMatcher
{
    private readonly YtMusicClient _yt;
    private readonly LocalLibraryService _local;
    private readonly ILogger<TrackMatcher> _logger;

    /// <summary>Initializes a new instance of the <see cref="TrackMatcher"/> class.</summary>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="local">Local library.</param>
    /// <param name="logger">Logger.</param>
    public TrackMatcher(YtMusicClient yt, LocalLibraryService local, ILogger<TrackMatcher> logger)
    {
        _yt = yt;
        _local = local;
        _logger = logger;
    }

    /// <summary>Matches a source track.</summary>
    /// <param name="src">Source track.</param>
    /// <param name="user">User (for library access).</param>
    /// <param name="preferLocal">Prefer local library items.</param>
    /// <param name="threshold">Minimum score for automatic acceptance.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The result.</returns>
    public async Task<MatchResult> MatchAsync(SourceTrack src, User? user, bool preferLocal, int threshold, CancellationToken ct)
    {
        var result = new MatchResult();

        if (src.ItemId is { } itemId && _local.GetItem(itemId) is MediaBrowser.Controller.Entities.Audio.Audio direct)
        {
            result.Status = "local";
            result.Score = 100;
            result.Track = LocalLibraryService.ToTrack(direct);
            return result;
        }

        // 1. local library
        (MediaBrowser.Controller.Entities.Audio.Audio Item, int Score)? local = null;
        if (!string.IsNullOrWhiteSpace(src.Title))
        {
            local = _local.FindLocalMatch(src.Title, src.Artists, src.Duration, user, src.Album);
            if (local is { } l && preferLocal && l.Score >= 78)
            {
                result.Status = "local";
                result.Score = l.Score;
                result.Track = LocalLibraryService.ToTrack(l.Item);
                return result;
            }
        }

        // 2. explicit YouTube id
        if (YtDlpService.IsValidVideoId(src.VideoId))
        {
            try
            {
                var t = await _yt.GetTrackAsync(src.VideoId!, ct).ConfigureAwait(false);
                if (t is not null)
                {
                    result.Status = "stream";
                    result.Score = 100;
                    result.Track = t;
                    return result;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Lookup of {VideoId} failed", src.VideoId);
            }

            if (string.IsNullOrWhiteSpace(src.Title))
            {
                result.Track = new TrackInfo { VideoId = src.VideoId, Title = src.VideoId! };
                result.Status = "stream";
                result.Score = 60;
                return result;
            }
        }

        // 3. YouTube Music search
        var scored = new List<(TrackInfo Track, int Score)>();
        var queries = BuildQueries(src);
        foreach (var (query, filter) in queries)
        {
            List<Shelf> shelves;
            try
            {
                shelves = await _yt.SearchAsync(query, filter, 10, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Search failed for {Query}", query);
                continue;
            }

            foreach (var t in shelves.SelectMany(s => s.Items).Where(i => i.Track is not null).Select(i => i.Track!).Take(12))
            {
                if (scored.Any(s => s.Track.VideoId == t.VideoId))
                {
                    continue;
                }

                scored.Add((t, Score(src, t)));
            }

            if (scored.Count > 0 && scored.Max(s => s.Score) >= Math.Max(threshold, 85))
            {
                break;
            }
        }

        scored = scored.OrderByDescending(s => s.Score).ToList();
        result.Candidates = scored.Take(6).Select(s => s.Track).ToList();
        var best = scored.FirstOrDefault();

        if (local is { } loc && (best.Track is null || loc.Score >= best.Score - 5))
        {
            result.Status = "local";
            result.Score = loc.Score;
            result.Track = LocalLibraryService.ToTrack(loc.Item);
            return result;
        }

        if (best.Track is not null && best.Score >= threshold)
        {
            result.Status = "stream";
            result.Score = best.Score;
            result.Track = best.Track;
            return result;
        }

        result.Status = "missing";
        result.Score = best.Track is null ? 0 : best.Score;
        return result;
    }

    private static List<(string Query, YtSearchFilter Filter)> BuildQueries(SourceTrack src)
    {
        var list = new List<(string, YtSearchFilter)>();
        var primary = src.Artists.FirstOrDefault() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(src.Isrc))
        {
            list.Add((src.Isrc!, YtSearchFilter.Songs));
        }

        if (!string.IsNullOrWhiteSpace(src.Title))
        {
            list.Add(((primary + " " + src.Title).Trim(), YtSearchFilter.Songs));
            var all = string.Join(" ", src.Artists);
            if (src.Artists.Count > 1)
            {
                list.Add(((src.Title + " " + all).Trim(), YtSearchFilter.Songs));
            }

            list.Add(((primary + " " + src.Title).Trim(), YtSearchFilter.Videos));
        }

        return list;
    }

    /// <summary>Scores a candidate against the source (0-100).</summary>
    /// <param name="src">Source.</param>
    /// <param name="c">Candidate.</param>
    /// <returns>Score.</returns>
    public static int Score(SourceTrack src, TrackInfo c)
    {
        var srcTitle = TextMatch.CoreTitle(src.Title);
        var candTitle = TextMatch.CoreTitle(c.Title);
        var titleSim = TextMatch.Similarity(srcTitle, candTitle);

        // the uploader sometimes puts "Artist - Title" in the title of videos
        if (titleSim < 0.8 && c.Title.Contains(" - ", StringComparison.Ordinal))
        {
            var after = TextMatch.CoreTitle(c.Title[(c.Title.IndexOf(" - ", StringComparison.Ordinal) + 3)..]);
            titleSim = Math.Max(titleSim, TextMatch.Similarity(srcTitle, after) * 0.95);
        }

        var srcArtists = src.Artists.SelectMany(TextMatch.SplitArtists).Distinct().ToList();
        var candArtists = c.Artists.SelectMany(a => TextMatch.SplitArtists(a.Name)).Distinct().ToList();
        var artistSim = TextMatch.ArtistSimilarity(srcArtists, candArtists);

        // artist may be embedded in the title of a video
        if (artistSim < 0.6 && srcArtists.Count > 0)
        {
            var nt = TextMatch.Normalize(c.Title);
            if (srcArtists.Any(a => a.Length > 2 && nt.Contains(a, StringComparison.Ordinal)))
            {
                artistSim = Math.Max(artistSim, 0.8);
            }
        }

        double score = (titleSim * 50) + (artistSim * 30);
        if (src.Duration is { } d && c.Duration is { } cd)
        {
            var diff = Math.Abs(d - cd);
            score += diff <= 2 ? 15 : diff <= 5 ? 11 : diff <= 10 ? 6 : diff <= 25 ? 0 : -20;
        }
        else
        {
            score += 7;
        }

        if (src.Album is not null && c.Album is not null && TextMatch.Similarity(TextMatch.Normalize(src.Album), TextMatch.Normalize(c.Album.Name)) > 0.8)
        {
            score += 5;
        }

        if (TextMatch.IsSuspectVersion(src.Title, c.Title))
        {
            score -= 30;
        }

        var sv = TextMatch.VersionTags(src.Title);
        var cv = TextMatch.VersionTags(c.Title);
        if (!sv.SetEquals(cv))
        {
            score -= 10;
        }

        if (YtParser.IsVideoType(c.VideoType))
        {
            score -= 4;
        }

        if (artistSim < 0.4)
        {
            score -= 15;
        }

        return (int)Math.Round(Math.Clamp(score, 0, 100));
    }
}
