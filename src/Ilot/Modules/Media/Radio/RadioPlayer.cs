using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Ilot.Localization;
using Ilot.Settings;

namespace Ilot.Modules.Media.Radio;

/// <summary>Where the radio is.</summary>
public enum RadioState
{
    /// <summary>No station: nothing is loaded, nothing listens to the network.</summary>
    Off,

    /// <summary>Reaching the station (or a mirror of it), until the first sound.</summary>
    Connecting,

    Playing,

    /// <summary>Paused by the user: the connection is closed (no data meanwhile); playing again starts from what airs then.</summary>
    Paused,

    /// <summary>The stream broke off: tried again in a moment, by itself.</summary>
    Retrying,

    /// <summary>Tried again and again, in vain (offline?): waits for the user.</summary>
    Unreachable,
}

/// <summary>
/// Live lofi radio, played by Windows' own media player (it decodes MP3 and AAC itself: no library, very little CPU). Live
/// always: a pause closes the connection (not a byte meanwhile) and playing again joins the broadcast where it is. A
/// stream that fails moves to the station's next mirror, then tries again a little later. It shows in Windows' media
/// controls (the keyboard's media keys drive it), and in the notch as any player does (see <see cref="MediaHub"/>).
/// </summary>
/// <remarks>
/// Nothing exists until a station is chosen; once it is stopped, the player is released (its Windows media session with
/// it). The track playing is read from the station's own API while it plays, when it has one (a few KB a minute).
/// </remarks>
public sealed class RadioPlayer : IDisposable
{
    /// <summary>Its source in the media snapshots: never the id of a real app.</summary>
    public const string SourceId = "Ilot.Radio";

    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)];

    // Connecting, or buffering, longer than this: the stream is taken for stuck, and the next mirror tried.
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(15);

    // SomaFM's song list is cached 10 s on its side; its tracks last minutes: every 30 s is plenty.
    private static readonly TimeSpan SomaPollInterval = TimeSpan.FromSeconds(30);

    private readonly DispatcherQueue _dispatcher;
    private readonly AppSettings _settings;
    private readonly DispatcherQueueTimer _retryTimer;
    private readonly DispatcherQueueTimer _stallTimer;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly RadioCovers _covers;
    private HttpClient? _http;
    private MediaPlayer? _player;
    private MediaSource? _source;
    private SystemMediaTransportControls? _smtc;
    private int _mirror;
    private int _mirrorsTried;
    private int _retries;
    private int _connection; // Each stream opened gets the next number (see ConnectionOf): events of an older one are ignored.
    private string? _trackTitle;
    private string? _trackArtist;
    private string? _trackCoverUrl;
    private MediaArtwork? _stationArtwork; // The station's cover (its own artwork).
    private MediaArtwork? _trackArtwork; // The track's, when the station gives one (Nightwave Plaza).

    public RadioPlayer(DispatcherQueue dispatcher, AppSettings settings, RadioCovers covers)
    {
        _dispatcher = dispatcher;
        _covers = covers;
        _settings = settings;
        _retryTimer = dispatcher.CreateTimer();
        _retryTimer.IsRepeating = false;
        _retryTimer.Tick += (_, _) => Connect();
        _stallTimer = dispatcher.CreateTimer();
        _stallTimer.IsRepeating = false;
        _stallTimer.Interval = StallLimit;
        _stallTimer.Tick += (_, _) => Fail("stalled");
        _pollTimer = dispatcher.CreateTimer();
        _pollTimer.IsRepeating = false;
        _pollTimer.Tick += async (_, _) => await PollNowPlayingAsync();

        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.RadioQuality))
            {
                OnQualityChanged();
            }
            else if (e.PropertyName == nameof(AppSettings.RadioVolume) && _player is not null)
            {
                _player.Volume = settings.RadioVolume;
            }
        };
    }

    public RadioStation? Station { get; private set; }

    public RadioState State { get; private set; }

    public RadioQuality Quality => _settings.RadioQuality switch
    {
        AppSettings.RadioLow => RadioQuality.Low,
        AppSettings.RadioHigh => RadioQuality.High,
        _ => RadioQuality.Medium,
    };

    /// <summary>The stream heard now (or next): the station's at the chosen quality.</summary>
    public RadioStream? Stream => Station?.StreamFor(Quality);

    /// <summary>A station is chosen (playing, paused or reaching it): the notch shows the radio.</summary>
    public bool IsActive => Station is not null;

    /// <summary>The user wants it to sound: it plays, or is reaching the station for that.</summary>
    public bool WantsSound => State is RadioState.Connecting or RadioState.Playing or RadioState.Retrying;

    /// <summary>The radio as the notch's player shows it.</summary>
    public MediaSnapshot Snapshot { get; private set; } = MediaSnapshot.Empty;

    /// <summary>Anything changed (the station, its state, the track…). On the UI thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The user started the radio (a station, or play again): other players may step aside.</summary>
    public event EventHandler? Started;

    /// <summary>Plays <paramref name="station"/>, live.</summary>
    public void Play(RadioStation station)
    {
        if (station == Station && WantsSound)
        {
            return;
        }

        bool other = station != Station;
        if (other)
        {
            _trackTitle = _trackArtist = _trackCoverUrl = null;
            _trackArtwork = _stationArtwork = null;
        }

        Station = station;
        _settings.RadioStation = station.Id;
        if (other)
        {
            _ = LoadCoverAsync(station);
        }

        _mirror = 0;
        _mirrorsTried = 0;
        _retries = 0;
        Connect();
        Started?.Invoke(this, EventArgs.Empty);
    }

    public void TogglePlayPause()
    {
        if (WantsSound)
        {
            Pause();
        }
        else
        {
            Resume();
        }
    }

    /// <summary>Stops listening: the connection closes. The station stays chosen.</summary>
    public void Pause()
    {
        if (Station is null || State == RadioState.Paused)
        {
            return;
        }

        Release();
        State = RadioState.Paused;
        Publish();
    }

    /// <summary>Joins the broadcast again, where it is now.</summary>
    public void Resume()
    {
        if (Station is null || WantsSound)
        {
            return;
        }

        _mirrorsTried = 0;
        _mirror = 0;
        _retries = 0;
        Connect();
        Started?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The next station of the mood it was chosen in (after the last one: the first).</summary>
    public void Next() => Step(1);

    public void Previous() => Step(-1);

    /// <summary>Puts the radio away: no station, the player released, Windows' media controls given back.</summary>
    public void Stop()
    {
        if (Station is null)
        {
            return;
        }

        Release();
        Station = null;
        State = RadioState.Off;
        _trackTitle = _trackArtist = _trackCoverUrl = null;
        _trackArtwork = _stationArtwork = null;
        if (_player is not null)
        {
            if (_smtc is not null)
            {
                _smtc.ButtonPressed -= OnButtonPressed;
                _smtc = null;
            }

            _player.MediaFailed -= OnMediaFailed;
            _player.MediaEnded -= OnMediaEnded;
            _player.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
            _player.Dispose();
            _player = null;
        }

        Publish();
    }

    public void Dispose()
    {
        Stop();
        _http?.Dispose();
    }

    /// <remarks>The mood last chosen in the list, if it has the station heard; else every station, in the catalogue's order.</remarks>
    private void Step(int direction)
    {
        var mood = RadioCatalog.FindMood(_settings.RadioMood, DateTime.Now);
        var stations = mood is not null && Station is not null && mood.StationIds.Contains(Station.Id)
            ? RadioCatalog.StationsOf(mood)
            : RadioCatalog.Stations;
        int index = Station is null ? -1 : stations.ToList().IndexOf(Station);
        int next = ((index < 0 ? 0 : index + direction) % stations.Count + stations.Count) % stations.Count;
        Play(stations[next]);
    }

    /// <summary>Another quality chosen: while it sounds, the stream changes at once (a blink of silence).</summary>
    private void OnQualityChanged()
    {
        if (WantsSound)
        {
            _mirror = 0;
            _mirrorsTried = 0;
            _retries = 0;
            Connect();
        }
        else
        {
            Publish(); // The rate shown.
        }
    }

    // ── Playback ────────────────────────────────────────────────────────────────────────────────────────────

    private void Connect()
    {
        if (Stream is not { } stream)
        {
            return;
        }

        _retryTimer.Stop();
        var player = EnsurePlayer();
        var previous = _source;
        string url = stream.Urls[_mirror % stream.Urls.Length];
        try
        {
            _source = MediaSource.CreateFromUri(new Uri(url));
            _source.CustomProperties[ConnectionKey] = ++_connection;
            player.Source = _source;
            player.Play();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Radio] {url}: {ex.Message}");
            _source = null;
        }

        previous?.Dispose();
        State = RadioState.Connecting;
        _stallTimer.Stop();
        _stallTimer.Start();
        Publish();
        if (_source is null)
        {
            Fail("not created");
        }
    }

    /// <summary>The stream closed, the network kept: the player stops, the source is let go (not a byte more).</summary>
    private void Release()
    {
        _retryTimer.Stop();
        _stallTimer.Stop();
        _pollTimer.Stop();
        if (_player is not null)
        {
            _player.Pause();
            _player.Source = null;
        }

        _source?.Dispose();
        _source = null;
    }

    /// <summary>
    /// The stream failed or stalled: the station's next mirror at once, each once; all failed, everything again in a moment,
    /// a little later each time; and in the end, the user decides.
    /// </summary>
    private void Fail(string why)
    {
        if (!WantsSound || Stream is not { } stream)
        {
            return;
        }

        Debug.WriteLine($"[Radio] {Station?.Id}: {why}");
        _stallTimer.Stop();
        if (++_mirrorsTried < stream.Urls.Length)
        {
            _mirror++;
            Connect();
            return;
        }

        _mirrorsTried = 0;
        Release();
        if (_retries < RetryDelays.Length)
        {
            _retryTimer.Interval = RetryDelays[_retries++];
            _retryTimer.Start();
            State = RadioState.Retrying;
        }
        else
        {
            State = RadioState.Unreachable;
        }

        Publish();
    }

    private MediaPlayer EnsurePlayer()
    {
        if (_player is not null)
        {
            return _player;
        }

        _player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Media, AutoPlay = false, Volume = _settings.RadioVolume };
        _player.MediaFailed += OnMediaFailed;
        _player.MediaEnded += OnMediaEnded;
        _player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;

        // Windows' media controls (the flyout, the keyboard's keys) driven by hand: a pause here closes the stream,
        // which the player's own handling would take for the end of the media.
        try
        {
            _player.CommandManager.IsEnabled = false;
            _smtc = _player.SystemMediaTransportControls;
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = _smtc.IsStopEnabled = true;
            _smtc.ButtonPressed += OnButtonPressed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Radio] Media controls unavailable: {ex.Message}");
            _smtc = null;
        }

        return _player;
    }

    private const string ConnectionKey = "Ilot.Radio.Connection";

    /// <summary>The number of the stream a player event is about (0: none, or not ours).</summary>
    private static int ConnectionOf(IMediaPlaybackSource? source)
    {
        try
        {
            return source is MediaSource media && media.CustomProperties.TryGetValue(ConnectionKey, out object? value) && value is int number ? number : 0;
        }
        catch (Exception)
        {
            return 0; // Disposed meanwhile.
        }
    }

    /// <summary>The event is about the stream open now (not one closed or replaced since).</summary>
    private bool IsCurrent(int connection) => connection != 0 && _source is not null && connection == _connection;

    private void OnPlaybackStateChanged(MediaPlaybackSession session, object args)
    {
        var state = session.PlaybackState;
        int connection = ConnectionOf(session.MediaPlayer.Source);
        _dispatcher.TryEnqueue(() =>
        {
            if (!IsCurrent(connection) || !WantsSound)
            {
                return;
            }

            if (state == MediaPlaybackState.Playing)
            {
                _stallTimer.Stop();
                _mirrorsTried = 0;
                _retries = 0;
                if (State != RadioState.Playing)
                {
                    State = RadioState.Playing;
                    Publish();
                    _ = PollNowPlayingAsync();
                }
            }
            else if (state is MediaPlaybackState.Buffering or MediaPlaybackState.Opening && !_stallTimer.IsRunning)
            {
                _stallTimer.Start();
            }
        });
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        int connection = ConnectionOf(sender.Source);
        string why = $"{args.Error} 0x{args.ExtendedErrorCode?.HResult:x8}";
        _dispatcher.TryEnqueue(() =>
        {
            if (IsCurrent(connection))
            {
                Fail(why);
            }
        });
    }

    // A live stream has no end: the server closed it (restarted, the network dropped).
    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        int connection = ConnectionOf(sender.Source);
        _dispatcher.TryEnqueue(() =>
        {
            if (IsCurrent(connection))
            {
                Fail("ended");
            }
        });
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _dispatcher.TryEnqueue(() =>
        {
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play:
                    Resume();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                case SystemMediaTransportControlsButton.Stop:
                    Pause();
                    break;
                case SystemMediaTransportControlsButton.Next:
                    Next();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    Previous();
                    break;
            }
        });
    }

    // ── What the notch and Windows show ─────────────────────────────────────────────────────────────────────

    private void Publish()
    {
        if (Station is not { } station)
        {
            Snapshot = MediaSnapshot.Empty;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        bool track = !string.IsNullOrWhiteSpace(_trackTitle);
        string title = track ? _trackTitle! : station.Name;
        string artist = track ? _trackArtist ?? "" : Loc.T(station.Tagline);
        Snapshot = new MediaSnapshot(
            SourceId, title, artist, station.Name, _trackArtwork ?? _stationArtwork,
            IsPlaying: WantsSound, CanPlayPause: true, CanSkipNext: true, CanSkipPrevious: true, CanSeek: false,
            MediaTimeline.None, IsLive: true);
        UpdateWindowsControls(title, artist, station);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateWindowsControls(string title, string artist, RadioStation station)
    {
        if (_smtc is not { } smtc)
        {
            return;
        }

        try
        {
            smtc.PlaybackStatus = State switch
            {
                RadioState.Playing => MediaPlaybackStatus.Playing,
                RadioState.Connecting or RadioState.Retrying => MediaPlaybackStatus.Changing,
                _ => MediaPlaybackStatus.Paused,
            };
            var display = smtc.DisplayUpdater;
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = title;
            display.MusicProperties.Artist = artist;
            display.MusicProperties.AlbumTitle = station.Name;
            if ((_trackArtwork ?? _stationArtwork) is { } cover)
            {
                display.Thumbnail = RandomAccessStreamReference.CreateFromStream(new MemoryStream(cover.Bytes).AsRandomAccessStream());
            }

            display.Update();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Radio] Media controls not updated: {ex.Message}");
        }
    }

    /// <summary>The station's own cover (fetched once, then read from disk): shown as soon as it is there.</summary>
    private async Task LoadCoverAsync(RadioStation station)
    {
        var artwork = await _covers.ArtworkAsync(station);
        if (Station == station && artwork is not null)
        {
            _stationArtwork = artwork;
            Publish();
        }
    }

    // ── The track playing ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Asks the station what it plays (SomaFM, Nightwave Plaza: a small JSON), while it plays only, and again later: every
    /// 30 s, or for Nightwave Plaza when the track ends (it tells its length). A station without an API keeps its name.
    /// </summary>
    private async Task PollNowPlayingAsync()
    {
        _pollTimer.Stop();
        if (Station is not { } station || State != RadioState.Playing || station.NowPlaying == RadioNowPlaying.None)
        {
            return;
        }

        var next = SomaPollInterval;
        bool answered = false;
        (string? Title, string? Artist, string? Cover) track = (null, null, null);
        try
        {
            _http ??= CreateHttp();
            if (station.NowPlaying == RadioNowPlaying.SomaFm)
            {
                using var json = JsonDocument.Parse(await _http.GetStringAsync($"https://somafm.com/songs/{station.NowPlayingId}.json"));
                var songs = json.RootElement.GetProperty("songs");
                if (songs.GetArrayLength() > 0)
                {
                    track = (Text(songs[0], "title"), Text(songs[0], "artist"), Text(songs[0], "albumArt"));
                }
            }
            else
            {
                using var json = JsonDocument.Parse(await _http.GetStringAsync("https://api.plaza.one/status"));
                var song = json.RootElement.GetProperty("song");
                track = (Text(song, "title"), Text(song, "artist"), Text(song, "artwork_sm_src") ?? Text(song, "artwork_src"));
                if (song.TryGetProperty("length", out var length) && song.TryGetProperty("position", out var position)
                    && length.TryGetInt32(out int total) && position.TryGetInt32(out int at))
                {
                    next = TimeSpan.FromSeconds(Math.Clamp(total - at + 3, 10, 180));
                }
            }

            answered = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Debug.WriteLine($"[Radio] Now playing unknown: {ex.Message}");
        }

        // Another station, or a pause, meanwhile: this answer is for nothing.
        if (Station != station || State != RadioState.Playing)
        {
            return;
        }

        // No answer (the network, for a moment): what is shown stays, asked again later.
        if (!answered)
        {
            _pollTimer.Interval = next;
            _pollTimer.Start();
            return;
        }

        if (track.Title != _trackTitle || track.Artist != _trackArtist)
        {
            _trackTitle = track.Title;
            _trackArtist = track.Artist;
            Publish();
        }

        if (track.Cover != _trackCoverUrl)
        {
            _trackCoverUrl = track.Cover;
            _ = LoadTrackCoverAsync(station, track.Cover);
        }

        _pollTimer.Interval = next;
        _pollTimer.Start();
    }

    /// <summary>The track's own cover, when the station gives one (Nightwave Plaza): in the station's place meanwhile.</summary>
    private async Task LoadTrackCoverAsync(RadioStation station, string? url)
    {
        var artwork = url is null ? null : await _covers.TrackArtworkAsync(url);
        if (Station == station && _trackCoverUrl == url && !ReferenceEquals(artwork, _trackArtwork))
        {
            _trackArtwork = artwork;
            Publish();
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Ilot/1.0");
        return http;
    }
}
