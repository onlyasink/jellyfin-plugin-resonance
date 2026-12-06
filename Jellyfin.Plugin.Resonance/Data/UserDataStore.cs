using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Resonance.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Data;

/// <summary>A streaming track saved to a user's library.</summary>
public sealed class SavedTrack
{
    /// <summary>Gets or sets the track metadata.</summary>
    public TrackInfo Track { get; set; } = new();

    /// <summary>Gets or sets when it was saved.</summary>
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets a value indicating whether the user explicitly saved the track ("Your Library").
    /// False means it is only referenced by a playlist / album and is kept so it stays playable.
    /// </summary>
    public bool InLibrary { get; set; } = true;
}

/// <summary>A saved album (streaming).</summary>
public sealed class SavedAlbum
{
    /// <summary>Gets or sets the album browse id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the artists.</summary>
    public List<ArtistRef> Artists { get; set; } = new();

    /// <summary>Gets or sets the year.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the cover.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the ordered video ids.</summary>
    public List<string> TrackIds { get; set; } = new();

    /// <summary>Gets or sets when it was saved.</summary>
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A followed artist.</summary>
public sealed class FollowedArtist
{
    /// <summary>Gets or sets the YT browse id (may be null for local-only artists).</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the Jellyfin artist id.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the image.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets when followed.</summary>
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A play recorded by the web player (used for recommendations).</summary>
public sealed class PlayEvent
{
    /// <summary>Gets or sets the track key.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the video id.</summary>
    public string? VideoId { get; set; }

    /// <summary>Gets or sets the Jellyfin item id.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the artists.</summary>
    public List<ArtistRef> Artists { get; set; } = new();

    /// <summary>Gets or sets the album name.</summary>
    public string? Album { get; set; }

    /// <summary>Gets or sets the thumbnail.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the time played.</summary>
    public DateTime PlayedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets seconds listened.</summary>
    public int Seconds { get; set; }

    /// <summary>Gets or sets a value indicating whether the track was skipped early.</summary>
    public bool Skipped { get; set; }

    /// <summary>Gets or sets the context the track was played from (radio, album, playlist ...).</summary>
    public string? Context { get; set; }
}

/// <summary>All Resonance data for one user.</summary>
public sealed class UserLibraryData
{
    /// <summary>Gets or sets saved streaming tracks by video id.</summary>
    public Dictionary<string, SavedTrack> Tracks { get; set; } = new();

    /// <summary>Gets or sets saved streaming albums by browse id.</summary>
    public Dictionary<string, SavedAlbum> Albums { get; set; } = new();

    /// <summary>Gets or sets followed artists keyed by browse id or "jf:{guid}".</summary>
    public Dictionary<string, FollowedArtist> Artists { get; set; } = new();

    /// <summary>Gets or sets the play history (newest last).</summary>
    public List<PlayEvent> History { get; set; } = new();

    /// <summary>Gets or sets disliked track keys (excluded from radio and mixes).</summary>
    public HashSet<string> Disliked { get; set; } = new();

    /// <summary>Gets or sets recent searches.</summary>
    public List<string> RecentSearches { get; set; } = new();

    /// <summary>Gets or sets the change counter (used for channel cache keys).</summary>
    public long Version { get; set; }
}

/// <summary>Thread-safe JSON persistence for per-user data.</summary>
public sealed class UserDataStore
{
    private const int MaxHistory = 5000;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ConcurrentDictionary<Guid, UserLibraryData> _cache = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();
    private readonly ILogger<UserDataStore> _logger;

    /// <summary>Initializes a new instance of the <see cref="UserDataStore"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public UserDataStore(ILogger<UserDataStore> logger)
    {
        _logger = logger;
    }

    /// <summary>Raised after a user's library changed.</summary>
    public event EventHandler<Guid>? Changed;

    private static string Dir
    {
        get
        {
            var d = Path.Combine(Plugin.Instance!.DataFolderPath, "users");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>Gets a snapshot of a user's data (do not mutate; use <see cref="UpdateAsync"/>).</summary>
    /// <param name="userId">User id.</param>
    /// <returns>Data.</returns>
    public UserLibraryData Get(Guid userId) => _cache.GetOrAdd(userId, Load);

    /// <summary>Returns the ids of all users with stored data.</summary>
    /// <returns>Ids.</returns>
    public IEnumerable<Guid> KnownUsers()
        => Directory.EnumerateFiles(Dir, "*.json")
            .Select(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty);

    /// <summary>Atomically mutates and persists a user's data.</summary>
    /// <param name="userId">User id.</param>
    /// <param name="mutate">Mutation; return false to skip saving.</param>
    /// <returns>A task.</returns>
    public async Task UpdateAsync(Guid userId, Func<UserLibraryData, bool> mutate)
    {
        var sem = _locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync().ConfigureAwait(false);
        bool changed;
        try
        {
            var data = Get(userId);
            lock (data)
            {
                changed = mutate(data);
                if (!changed)
                {
                    return;
                }

                data.Version++;
                if (data.History.Count > MaxHistory)
                {
                    data.History.RemoveRange(0, data.History.Count - MaxHistory);
                }
            }

            await SaveAsync(userId, data).ConfigureAwait(false);
        }
        finally
        {
            sem.Release();
        }

        Changed?.Invoke(this, userId);
    }

    private UserLibraryData Load(Guid userId)
    {
        var path = Path.Combine(Dir, userId.ToString("N") + ".json");
        try
        {
            if (File.Exists(path))
            {
                using var fs = File.OpenRead(path);
                return JsonSerializer.Deserialize<UserLibraryData>(fs, JsonOpts) ?? new UserLibraryData();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogError(ex, "Failed to read Resonance data for user {UserId}; starting fresh (a backup is kept)", userId);
            try
            {
                File.Copy(path, path + ".corrupt-" + DateTime.UtcNow.Ticks, true);
            }
            catch (IOException)
            {
            }
        }

        return new UserLibraryData();
    }

    private static async Task SaveAsync(Guid userId, UserLibraryData data)
    {
        var path = Path.Combine(Dir, userId.ToString("N") + ".json");
        var tmp = path + ".tmp";
        string json;
        lock (data)
        {
            json = JsonSerializer.Serialize(data, JsonOpts);
        }

        await File.WriteAllTextAsync(tmp, json).ConfigureAwait(false);
        File.Move(tmp, path, true);
    }
}
