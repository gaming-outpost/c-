using LibVLCSharp.Shared;

namespace CoastalCommandCenter.Services;

/// <summary>
/// Manages the LibVLC instance and creates/destroys media players.
/// VLC handles HLS, RTSP, HTTP streams, and yt-dlp-extracted URLs natively.
/// </summary>
public class VlcPlayerService : IDisposable
{
    public sealed record ActiveCapture(MediaPlayer Player, string NormalizedUrl);

    private LibVLC? _libVlc;
    private readonly object _lock = new();
    private readonly List<MediaPlayer> _activePlayers = [];
    private readonly Dictionary<MediaPlayer, string> _playerUrls = [];
    private bool _disposed;

    /// <summary>
    /// The shared LibVLC instance. Lazily initialized.
    /// </summary>
    public LibVLC LibVLC
    {
        get
        {
            if (_libVlc == null)
            {
                lock (_lock)
                {
                    _libVlc ??= new LibVLC(
                        "--no-video-title-show",        // Don't overlay filename
                        "--network-caching=1000",       // 1s network buffer (low latency)
                        "--live-caching=500",           // 500ms live cache
                        "--clock-jitter=0",
                        "--no-osd",                     // No on-screen display
                        "--quiet"                       // Less console noise
                    );
                }
            }
            return _libVlc;
        }
    }

    /// <summary>
    /// Create a new MediaPlayer attached to our shared LibVLC.
    /// The caller is responsible for setting the VideoView handle.
    /// </summary>
    public MediaPlayer CreatePlayer()
    {
        var player = new MediaPlayer(LibVLC);
        lock (_lock)
        {
            _activePlayers.Add(player);
        }
        return player;
    }

    /// <summary>
    /// Create a muted player with optional video-title suppression.
    /// Convenience wrapper over <see cref="CreatePlayer"/>.
    /// </summary>
    public MediaPlayer CreateMutedPlayer(bool disableVideoTitle = true)
    {
        var player = CreatePlayer();
        player.Mute = true;

        if (disableVideoTitle)
        {
            try
            {
                player.SetVideoTitleDisplay(Position.Disable, 0U);
            }
            catch
            {
                // Backends may not expose this API.
            }
        }

        return player;
    }

    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "rtsp", "rtp"
    };

    /// <summary>
    /// Play an HLS or direct stream URL on a given player.
    /// Only http, https, rtsp, and rtp schemes are allowed.
    /// </summary>
    public void PlayStream(MediaPlayer player, string url, int networkCachingMs = 1000, bool suppressVideoTitle = true)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !AllowedSchemes.Contains(uri.Scheme))
        {
            throw new ArgumentException(
                $"URL scheme '{(Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Scheme : "invalid")}' is not allowed. Only HTTP, HTTPS, RTSP, and RTP are supported.",
                nameof(url));
        }

        // Stop any current playback
        if (player.IsPlaying)
            player.Stop();

        using var media = new Media(LibVLC, uri);

        // Optimize for live streams
        media.AddOption($":network-caching={Math.Max(100, networkCachingMs)}");
        media.AddOption(":live-caching=500");
        if (suppressVideoTitle)
        {
            media.AddOption(":no-video-title-show");
            media.AddOption(":input-title-format=");
            media.AddOption(":no-osd");
        }

        var normalizedUrl = NormalizeStreamUrl(uri.ToString());
        lock (_lock)
        {
            _playerUrls[player] = normalizedUrl;
        }

        player.Play(media);
    }

    /// <summary>
    /// Stop and release a player.
    /// </summary>
    public void StopPlayer(MediaPlayer player)
    {
        try
        {
            if (player.IsPlaying)
                player.Stop();
        }
        catch { /* Player may already be disposed */ }
    }

    public IReadOnlyList<ActiveCapture> GetAllActiveCaptures()
    {
        lock (_lock)
        {
            return _activePlayers
                .Where(player => _playerUrls.TryGetValue(player, out var url) && !string.IsNullOrWhiteSpace(url))
                .Select(player => new ActiveCapture(player, _playerUrls[player]))
                .ToList();
        }
    }

    /// <summary>
    /// Destroy a player and remove from tracking.
    /// </summary>
    public void DestroyPlayer(MediaPlayer player)
    {
        try
        {
            StopPlayer(player);
            lock (_lock)
            {
                _activePlayers.Remove(player);
                _playerUrls.Remove(player);
            }
            player.Dispose();
        }
        catch { /* Best effort cleanup */ }
    }

    /// <summary>
    /// Stop all active players (e.g., on app shutdown).
    /// </summary>
    public void StopAll()
    {
        lock (_lock)
        {
            foreach (var p in _activePlayers.ToList())
            {
                try
                {
                    if (p.IsPlaying) p.Stop();
                    p.Dispose();
                }
                catch { }
            }
            _activePlayers.Clear();
            _playerUrls.Clear();
        }
    }

    private static string NormalizeStreamUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url.Trim();
        }

        var builder = new UriBuilder(uri)
        {
            Fragment = string.Empty
        };

        return builder.Uri.ToString().TrimEnd('/');
    }

    /// <summary>Stops all players and disposes the shared LibVLC instance.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        StopAll();
        _libVlc?.Dispose();
        _libVlc = null;
        GC.SuppressFinalize(this);
    }
}
