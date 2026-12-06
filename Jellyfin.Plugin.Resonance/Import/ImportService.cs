using System.Collections.Concurrent;
using System.Text.Json;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Downloads;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Import;

/// <summary>Import options.</summary>
public sealed class ImportOptions
{
    /// <summary>Gets or sets what to do with tracks not in the library: "stream" (save as streaming), "download" (queue downloads), "skip".</summary>
    public string Missing { get; set; } = "stream";

    /// <summary>Gets or sets a value indicating whether to create the playlist(s) automatically once matching completes.</summary>
    public bool AutoCreate { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether low-confidence matches are included automatically (otherwise left for review).</summary>
    public bool IncludeLowConfidence { get; set; }

    /// <summary>Gets or sets a name override (single playlist imports).</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets a value indicating whether created playlists are public on this server.</summary>
    public bool Public { get; set; }

    /// <summary>Gets or sets a value indicating whether matched streaming tracks are also saved to "Your Library".</summary>
    public bool SaveToLibrary { get; set; }

    /// <summary>Gets or sets an existing Jellyfin playlist to append to instead of creating a new one.</summary>
    public Guid? TargetPlaylistId { get; set; }

    /// <summary>Gets or sets indices of playlists to import when the source contains several (null = all).</summary>
    public List<int>? Select { get; set; }
}

/// <summary>One line of an import.</summary>
public sealed class ImportEntry
{
    /// <summary>Gets or sets the position.</summary>
    public int Index { get; set; }

    /// <summary>Gets or sets the source description.</summary>
    public SourceTrack Source { get; set; } = new();

    /// <summary>Gets or sets the match.</summary>
    public MatchResult? Match { get; set; }

    /// <summary>Gets or sets a value indicating whether the entry will be included.</summary>
    public bool Include { get; set; } = true;
}

/// <summary>A playlist inside an import job.</summary>
public sealed class ImportPlaylist
{
    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the image.</summary>
    public string? Image { get; set; }

    /// <summary>Gets or sets the source kind.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Gets or sets the entries.</summary>
    public List<ImportEntry> Entries { get; set; } = new();

    /// <summary>Gets or sets the created Jellyfin playlist id.</summary>
    public Guid? PlaylistId { get; set; }

    /// <summary>Gets or sets warnings.</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>Gets the number of entries matched locally.</summary>
    public int LocalCount => Entries.Count(e => e.Match?.Status == "local");

    /// <summary>Gets the number of entries matched on YouTube Music.</summary>
    public int StreamCount => Entries.Count(e => e.Match?.Status == "stream");

    /// <summary>Gets the number of unmatched entries.</summary>
    public int MissingCount => Entries.Count(e => e.Match is not null && e.Match.Status == "missing");
}

/// <summary>An import job.</summary>
public sealed class ImportJob
{
    /// <summary>Gets or sets the id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Gets or sets the user.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the status: reading, matching, review, creating, done, failed, cancelled.</summary>
    public string Status { get; set; } = "reading";

    /// <summary>Gets or sets progress 0-100.</summary>
    public double Progress { get; set; }

    /// <summary>Gets or sets the error.</summary>
    public string? Error { get; set; }

    /// <summary>Gets or sets the options.</summary>
    public ImportOptions Options { get; set; } = new();

    /// <summary>Gets or sets the playlists.</summary>
    public List<ImportPlaylist> Playlists { get; set; } = new();

    /// <summary>Gets or sets a short description of the input.</summary>
    public string? InputSummary { get; set; }

    /// <summary>Gets or sets when created.</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Runs imports from Spotify, Apple Music, YouTube and text files into Jellyfin playlists.</summary>
public sealed class ImportService
{
    private readonly ImportSourceReader _reader;
    private readonly TrackMatcher _matcher;
    private readonly PlaylistService _playlists;
    private readonly StreamingLibraryService _streaming;
    private readonly DownloadService _downloads;
    private readonly IUserManager _userManager;
    private readonly ILogger<ImportService> _logger;
    private readonly ConcurrentDictionary<string, ImportJob> _jobs = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cts = new();
    private bool _loaded;

    /// <summary>Initializes a new instance of the <see cref="ImportService"/> class.</summary>
    /// <param name="reader">Reader.</param>
    /// <param name="matcher">Matcher.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="streaming">Streaming library.</param>
    /// <param name="downloads">Downloads.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="logger">Logger.</param>
    public ImportService(ImportSourceReader reader, TrackMatcher matcher, PlaylistService playlists, StreamingLibraryService streaming, DownloadService downloads, IUserManager userManager, ILogger<ImportService> logger)
    {
        _reader = reader;
        _matcher = matcher;
        _playlists = playlists;
        _streaming = streaming;
        _downloads = downloads;
        _userManager = userManager;
        _logger = logger;
    }

    private static string Dir
    {
        get
        {
            var d = Path.Combine(Plugin.Instance!.DataFolderPath, "imports");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>Reads the input without matching (used for multi-playlist sources to choose what to import).</summary>
    /// <param name="input">Input.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlists.</returns>
    public Task<List<ParsedPlaylist>> PreviewAsync(ImportInput input, CancellationToken ct) => _reader.ReadAsync(input, ct);

    /// <summary>Starts an import job.</summary>
    /// <param name="user">User.</param>
    /// <param name="input">Input.</param>
    /// <param name="options">Options.</param>
    /// <returns>The job.</returns>
    public ImportJob Start(User user, ImportInput input, ImportOptions options)
    {
        EnsureLoaded();
        var job = new ImportJob
        {
            UserId = user.Id,
            Options = options,
            InputSummary = input.Url ?? input.FileName ?? (input.Content?.Length > 60 ? input.Content[..60] + "…" : input.Content),
        };
        _jobs[job.Id] = job;
        var cts = new CancellationTokenSource();
        _cts[job.Id] = cts;
        _ = Task.Run(() => RunAsync(job, user, input, cts.Token));
        return job;
    }

    /// <summary>Gets a job.</summary>
    /// <param name="userId">User.</param>
    /// <param name="id">Job id.</param>
    /// <returns>Job.</returns>
    public ImportJob Get(Guid userId, string id)
    {
        EnsureLoaded();
        return _jobs.TryGetValue(id, out var j) && j.UserId == userId ? j : throw new KeyNotFoundException("Import not found");
    }

    /// <summary>Lists a user's jobs.</summary>
    /// <param name="userId">User.</param>
    /// <returns>Jobs (without entries).</returns>
    public List<ImportJob> List(Guid userId)
    {
        EnsureLoaded();
        return _jobs.Values.Where(j => j.UserId == userId).OrderByDescending(j => j.CreatedAt).ToList();
    }

    /// <summary>Cancels a job.</summary>
    /// <param name="userId">User.</param>
    /// <param name="id">Job id.</param>
    public void Cancel(Guid userId, string id)
    {
        var job = Get(userId, id);
        if (_cts.TryGetValue(id, out var c))
        {
            c.Cancel();
        }

        if (job.Status is "reading" or "matching" or "review")
        {
            job.Status = "cancelled";
        }

        Save(job);
    }

    /// <summary>Deletes a job.</summary>
    /// <param name="userId">User.</param>
    /// <param name="id">Job id.</param>
    public void Delete(Guid userId, string id)
    {
        Get(userId, id);
        _jobs.TryRemove(id, out _);
        try
        {
            File.Delete(Path.Combine(Dir, id + ".json"));
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Fixes an entry: choose another candidate, provide a track, or exclude it.</summary>
    /// <param name="userId">User.</param>
    /// <param name="jobId">Job.</param>
    /// <param name="playlistIndex">Playlist index.</param>
    /// <param name="entryIndex">Entry index.</param>
    /// <param name="track">The chosen track (null with include=false excludes).</param>
    /// <param name="include">Include flag.</param>
    /// <returns>Updated entry.</returns>
    public ImportEntry UpdateEntry(Guid userId, string jobId, int playlistIndex, int entryIndex, TrackInfo? track, bool include)
    {
        var job = Get(userId, jobId);
        var entry = job.Playlists[playlistIndex].Entries.First(e => e.Index == entryIndex);
        entry.Include = include;
        if (track is not null)
        {
            entry.Match ??= new MatchResult();
            entry.Match.Track = track;
            entry.Match.Status = track.Source == "local" ? "local" : "stream";
            entry.Match.Score = 100;
        }

        Save(job);
        return entry;
    }

    /// <summary>Re-runs matching for one entry with a custom query.</summary>
    /// <param name="user">User.</param>
    /// <param name="jobId">Job.</param>
    /// <param name="playlistIndex">Playlist index.</param>
    /// <param name="entryIndex">Entry index.</param>
    /// <param name="query">Replacement "Artist - Title" text.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The entry.</returns>
    public async Task<ImportEntry> RematchAsync(User user, string jobId, int playlistIndex, int entryIndex, string query, CancellationToken ct)
    {
        var job = Get(user.Id, jobId);
        var entry = job.Playlists[playlistIndex].Entries.First(e => e.Index == entryIndex);
        var (artist, title) = ImportSourceReader.SplitLine(query, "artist-title");
        var src = new SourceTrack { Title = title, Artists = artist is null ? entry.Source.Artists : new List<string> { artist }, Duration = entry.Source.Duration, Album = entry.Source.Album };
        entry.Match = await _matcher.MatchAsync(src, user, Plugin.Instance!.Configuration.ImportPreferLocal, 0, ct).ConfigureAwait(false);
        entry.Include = entry.Match.Track is not null;
        Save(job);
        return entry;
    }

    /// <summary>Creates the playlists for a job in review.</summary>
    /// <param name="user">User.</param>
    /// <param name="jobId">Job.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The job.</returns>
    public async Task<ImportJob> FinalizeAsync(User user, string jobId, CancellationToken ct)
    {
        var job = Get(user.Id, jobId);
        if (job.Status is not ("review" or "done" or "failed"))
        {
            throw new InvalidOperationException("The import is still running.");
        }

        await CreatePlaylistsAsync(job, user, ct).ConfigureAwait(false);
        return job;
    }

    // ===================================================================== run

    private async Task RunAsync(ImportJob job, User user, ImportInput input, CancellationToken ct)
    {
        try
        {
            job.Status = "reading";
            var parsed = await _reader.ReadAsync(input, ct).ConfigureAwait(false);
            if (job.Options.Select is { Count: > 0 } sel)
            {
                parsed = parsed.Where((_, i) => sel.Contains(i)).ToList();
            }

            if (parsed.Count == 0 || parsed.All(p => p.Tracks.Count == 0))
            {
                throw new InvalidOperationException("No tracks were found in the input.");
            }

            job.Playlists = parsed.Select(p => new ImportPlaylist
            {
                Name = parsed.Count == 1 && !string.IsNullOrWhiteSpace(job.Options.Name) ? job.Options.Name! : p.Name,
                Description = p.Description,
                Image = p.Image,
                Source = p.Source,
                Warnings = p.Warnings,
                Entries = p.Tracks.Select((t, i) => new ImportEntry { Index = i, Source = t }).ToList(),
            }).ToList();

            job.Status = "matching";
            Save(job);
            var cfg = Plugin.Instance!.Configuration;
            var all = job.Playlists.SelectMany(p => p.Entries).ToList();
            var done = 0;

            // cache identical lines (common in merged exports)
            var memo = new ConcurrentDictionary<string, Task<MatchResult>>();
            await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (e, token) =>
            {
                var key = string.Join(",", e.Source.Artists) + "|" + e.Source.Title + "|" + e.Source.VideoId + "|" + e.Source.ItemId;
                try
                {
                    e.Match = await memo.GetOrAdd(key, _ => _matcher.MatchAsync(e.Source, user, cfg.ImportPreferLocal, cfg.ImportMatchThreshold, token)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Matching failed for {Track}", e.Source.Display);
                    e.Match = new MatchResult { Status = "missing" };
                }

                e.Include = e.Match.Status != "missing" || (job.Options.IncludeLowConfidence && e.Match.Candidates.Count > 0);
                if (e.Match.Status == "missing" && job.Options.IncludeLowConfidence && e.Match.Candidates.Count > 0)
                {
                    e.Match.Track = e.Match.Candidates[0];
                    e.Match.Status = "stream";
                }

                if (job.Options.Missing == "skip" && e.Match.Status == "stream")
                {
                    e.Include = false;
                }

                var n = Interlocked.Increment(ref done);
                job.Progress = n * 100.0 / all.Count;
                if (n % 25 == 0)
                {
                    Save(job);
                }
            }).ConfigureAwait(false);

            job.Status = "review";
            Save(job);
            if (job.Options.AutoCreate)
            {
                await CreatePlaylistsAsync(job, user, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Import {Id} failed", job.Id);
            job.Status = "failed";
            job.Error = ex.Message;
        }
        finally
        {
            Save(job);
            _cts.TryRemove(job.Id, out _);
        }
    }

    private async Task CreatePlaylistsAsync(ImportJob job, User user, CancellationToken ct)
    {
        job.Status = "creating";
        Save(job);
        try
        {
            foreach (var p in job.Playlists)
            {
                var tracks = p.Entries.Where(e => e.Include && e.Match?.Track is not null).Select(e => e.Match!.Track!).ToList();
                if (tracks.Count == 0)
                {
                    continue;
                }

                if (job.Options.SaveToLibrary)
                {
                    await _streaming.SaveTracksAsync(user, tracks.Where(t => t.Source != "local").ToList(), true, ct).ConfigureAwait(false);
                }

                if (p.PlaylistId is { } existing)
                {
                    // re-finalising: append whatever isn't in there yet
                    await _playlists.AddAsync(user, existing, tracks, true, ct).ConfigureAwait(false);
                }
                else if (job.Options.TargetPlaylistId is { } target)
                {
                    await _playlists.AddAsync(user, target, tracks, true, ct).ConfigureAwait(false);
                    p.PlaylistId = target;
                }
                else
                {
                    var desc = string.IsNullOrWhiteSpace(p.Description) ? "Imported from " + p.Source : p.Description;
                    p.PlaylistId = await _playlists.CreateAsync(user, p.Name, tracks, job.Options.Public, desc, ct).ConfigureAwait(false);
                }

                if (job.Options.Missing == "download")
                {
                    var toDownload = tracks.Where(t => t.Source != "local" && t.VideoId is not null).ToList();
                    if (toDownload.Count > 0)
                    {
                        _downloads.Enqueue(user, toDownload);
                    }
                }
            }

            job.Status = "done";
            job.Progress = 100;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            job.Status = "failed";
            job.Error = ex.Message;
            throw;
        }
        finally
        {
            Save(job);
        }
    }

    // ===================================================================== persistence

    private void Save(ImportJob job)
    {
        try
        {
            File.WriteAllText(Path.Combine(Dir, job.Id + ".json"), JsonSerializer.Serialize(job));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not save import job");
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
        {
            try
            {
                var job = JsonSerializer.Deserialize<ImportJob>(File.ReadAllText(f));
                if (job is null)
                {
                    continue;
                }

                if (DateTime.UtcNow - job.CreatedAt > TimeSpan.FromDays(30))
                {
                    File.Delete(f);
                    continue;
                }

                if (job.Status is "reading" or "matching" or "creating")
                {
                    job.Status = "failed";
                    job.Error = "Interrupted by a server restart.";
                }

                _jobs[job.Id] = job;
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _logger.LogDebug(ex, "Bad import file {File}", f);
            }
        }
    }
}
