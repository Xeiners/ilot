using Ilot.Modules.Media.Radio;

namespace Ilot.Modules.Media;

/// <summary>
/// What the notch's player shows and drives: the lofi radio (<see cref="RadioPlayer"/>) while it is chosen, else the
/// system's media session (<see cref="MediaSessionService"/>: Spotify, YouTube…). One sound at a time, as on a phone:
/// starting the radio pauses the music playing; music starting elsewhere pauses the radio.
/// </summary>
public sealed class MediaHub : IMediaSessionService
{
    private readonly MediaSessionService _system;
    private readonly RadioPlayer _radio;
    private bool _systemPlayed;

    public MediaHub(MediaSessionService system, RadioPlayer radio)
    {
        _system = system;
        _radio = radio;
        _system.SnapshotChanged += (_, snapshot) => OnSystemChanged(snapshot);
        _radio.Changed += (_, _) => Publish();
        _radio.Started += async (_, _) =>
        {
            // It played already (_systemPlayed stays true): until its pause lands, its reports are no start to answer.
            if (_system.Current.IsPlaying)
            {
                await _system.PauseAsync();
            }
        };
    }

    public MediaSnapshot Current => ShowsRadio ? _radio.Snapshot : _system.Current;

    public event EventHandler<MediaSnapshot>? SnapshotChanged;

    /// <summary>
    /// The radio, unless it is paused while something else plays (Spotify started after it): the one making sound wins, as
    /// between other players.
    /// </summary>
    private bool ShowsRadio => _radio.IsActive && (_radio.WantsSound || !_system.Current.IsPlaying);

    public Task StartAsync() => _system.StartAsync();

    public Task<bool> TogglePlayPauseAsync()
    {
        if (!ShowsRadio)
        {
            return _system.TogglePlayPauseAsync();
        }

        _radio.TogglePlayPause();
        return Task.FromResult(true);
    }

    public Task<bool> SkipNextAsync()
    {
        if (!ShowsRadio)
        {
            return _system.SkipNextAsync();
        }

        _radio.Next();
        return Task.FromResult(true);
    }

    public Task<bool> SkipPreviousAsync()
    {
        if (!ShowsRadio)
        {
            return _system.SkipPreviousAsync();
        }

        _radio.Previous();
        return Task.FromResult(true);
    }

    public Task<bool> SeekAsync(TimeSpan position) => ShowsRadio ? Task.FromResult(false) : _system.SeekAsync(position);

    /// <summary>Music started elsewhere while the radio plays: the radio pauses (and the notch shows that music).</summary>
    private void OnSystemChanged(MediaSnapshot snapshot)
    {
        bool started = snapshot.IsPlaying && !_systemPlayed;
        _systemPlayed = snapshot.IsPlaying;
        if (started && _radio.WantsSound)
        {
            _radio.Pause(); // Publishes.
            return;
        }

        Publish();
    }

    private void Publish() => SnapshotChanged?.Invoke(this, Current);
}
