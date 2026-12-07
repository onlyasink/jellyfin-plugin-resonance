using System.Collections.Concurrent;
using Jellyfin.Plugin.Resonance.Library;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Scrobbling;

/// <summary>
/// Scrobbles music played in Jellyfin's own apps (Jellyfin Web, Finamp, Symfonium, …) from the server's
/// playback reports. Resonance's own player reports its plays directly, so its sessions are ignored here.
/// </summary>
public sealed class JellyfinPlaybackRecorder : IHostedService
{
    /// <summary>The client name Resonance's web player and apps sign in with.</summary>
    public const string ResonanceClient = "Resonance";

    private readonly ISessionManager _sessions;
    private readonly ScrobbleStore _store;
    private readonly ConcurrentDictionary<string, Listen> _active = new();

    /// <summary>Initializes a new instance of the <see cref="JellyfinPlaybackRecorder"/> class.</summary>
    /// <param name="sessions">Session manager.</param>
    /// <param name="store">Scrobble store.</param>
    public JellyfinPlaybackRecorder(ISessionManager sessions, ScrobbleStore store)
    {
        _sessions = sessions;
        _store = store;
    }

    /// <summary>One track being played on one device.</summary>
    internal sealed class Listen
    {
        public required AudioItem Item { get; init; }

        public required List<Guid> Users { get; init; }

        public required string Client { get; init; }

        public long StartedAt { get; init; }

        public DateTime LastSeen { get; set; }

        public bool Paused { get; set; }

        public double Listened { get; set; }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart += OnStart;
        _sessions.PlaybackProgress += OnProgress;
        _sessions.PlaybackStopped += OnStopped;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStart -= OnStart;
        _sessions.PlaybackProgress -= OnProgress;
        _sessions.PlaybackStopped -= OnStopped;
        return Task.CompletedTask;
    }

    private static bool Relevant(PlaybackProgressEventArgs e, out AudioItem audio)
    {
        audio = (e.Item as AudioItem)!;
        return audio is not null
            && e.Users is { Count: > 0 }
            && !string.Equals(e.ClientName, ResonanceClient, StringComparison.OrdinalIgnoreCase);
    }

    private static string DeviceKey(PlaybackProgressEventArgs e) => e.Session?.Id ?? e.DeviceId ?? e.ClientName ?? string.Empty;

    /// <summary>Converts a library track to a scrobble.</summary>
    /// <param name="a">Audio item.</param>
    /// <param name="source">Source label.</param>
    /// <returns>Scrobble.</returns>
    internal static Scrobble ToScrobble(AudioItem a, string source)
    {
        var t = LocalLibraryService.ToTrack(a);
        return new Scrobble
        {
            Title = t.Title,
            Artists = t.Artists.Select(x => x.Name).ToList(),
            Album = t.Album?.Name,
            Duration = t.Duration,
            ItemId = a.Id,
            VideoId = t.VideoId,
            Thumbnail = t.Thumbnail,
            Source = source,
        };
    }

    private void OnStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (!Relevant(e, out var audio))
            {
                return;
            }

            var key = DeviceKey(e);

            // Some clients start the next track without stopping the last one.
            if (_active.TryRemove(key, out var previous) && previous.Item.Id != audio.Id)
            {
                Finish(previous);
            }

            Prune();
            var now = DateTime.UtcNow;
            var listen = new Listen
            {
                Item = audio,
                Users = e.Users.Select(u => u.Id).ToList(),
                Client = e.ClientName ?? "Jellyfin",
                StartedAt = new DateTimeOffset(now).ToUnixTimeSeconds(),
                LastSeen = now,
                Paused = e.IsPaused,
            };
            _active[key] = listen;
            foreach (var u in listen.Users.Where(u => _store.GetSettings(u).RecordJellyfinClients))
            {
                _store.SetNowPlaying(u, ToScrobble(audio, "jellyfin:" + listen.Client));
            }
        }
        catch (Exception ex)
        {
            _store.LogFailure(ex, "playback start");
        }
    }

    private void OnProgress(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (!Relevant(e, out var audio))
            {
                return;
            }

            if (_active.TryGetValue(DeviceKey(e), out var listen) && listen.Item.Id == audio.Id)
            {
                Tick(listen, e.IsPaused);
            }
            else
            {
                // Missed the start (e.g. the server restarted mid-song): begin counting from here.
                OnStart(sender, e);
            }
        }
        catch (Exception ex)
        {
            _store.LogFailure(ex, "playback progress");
        }
    }

    private void OnStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (!Relevant(e, out var audio))
            {
                return;
            }

            if (_active.TryGetValue(DeviceKey(e), out var listen) && listen.Item.Id == audio.Id)
            {
                _active.TryRemove(DeviceKey(e), out _);
                Tick(listen, true);
                Finish(listen);
            }
        }
        catch (Exception ex)
        {
            _store.LogFailure(ex, "playback stop");
        }
    }

    private static void Tick(Listen listen, bool pausedNow)
    {
        var now = DateTime.UtcNow;
        if (!listen.Paused)
        {
            listen.Listened += (now - listen.LastSeen).TotalSeconds;
        }

        listen.LastSeen = now;
        listen.Paused = pausedNow;
    }

    private void Finish(Listen listen)
    {
        if (listen.Paused is false)
        {
            Tick(listen, true);
        }

        var duration = listen.Item.RunTimeTicks is { } rt ? (int)TimeSpan.FromTicks(rt).TotalSeconds : (int?)null;
        var listened = listen.Listened;
        if (duration is { } d)
        {
            listened = Math.Min(listened, d);
        }

        foreach (var u in listen.Users)
        {
            _store.ClearNowPlaying(u, listen.Item.Name);
            if (!ScrobbleStore.Qualifies(duration, listened) || !_store.GetSettings(u).RecordJellyfinClients)
            {
                continue;
            }

            var s = ToScrobble(listen.Item, "jellyfin:" + listen.Client);
            s.PlayedAt = listen.StartedAt;
            _store.Add(u, s, (int)Math.Round(listened));
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow.AddHours(-6);
        foreach (var (k, v) in _active)
        {
            if (v.LastSeen < cutoff)
            {
                _active.TryRemove(k, out _);
            }
        }
    }
}
