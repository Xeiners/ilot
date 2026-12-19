using Microsoft.UI.Dispatching;

namespace Ilot.Composition;

/// <summary>
/// One clock for what the UI thread moves image by image (the visualizer, the karaoke, a long line of lyrics scrolling):
/// about 30 images a second, all of them on the same beat, so the compositor draws 30 images a second in all, not 30 for
/// each. Never the screen's rate (144 Hz and more): as long as a compositor animation runs, every image of the screen is
/// drawn, which is why these move in steps instead.
/// </summary>
/// <remarks>
/// It ticks only while someone has joined (<see cref="Join"/>), faster (60 a second) while one of them asks to
/// (<see cref="Pacer.Fast"/>: the open player, looked at). UI thread only.
/// </remarks>
public static class FramePace
{
    public static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(33);
    public static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(16);

    private static readonly List<Pacer> Members = [];
    private static DispatcherQueueTimer? _timer;

    /// <summary><paramref name="tick"/> is called on each beat until the returned pacer is disposed.</summary>
    public static Pacer Join(Action tick)
    {
        var pacer = new Pacer(tick);
        Members.Add(pacer);
        Retime();
        return pacer;
    }

    private static void Leave(Pacer pacer)
    {
        Members.Remove(pacer);
        Retime();
    }

    /// <summary>Starts, stops or changes the pace after a member came, left, or asked for another speed.</summary>
    private static void Retime()
    {
        if (Members.Count == 0)
        {
            _timer?.Stop();
            return;
        }

        if (_timer is null)
        {
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.Tick += (_, _) => Beat();
        }

        var pace = Members.Any(member => member.Fast) ? Quick : Slow;
        if (_timer.Interval != pace)
        {
            _timer.Interval = pace;
            _timer.Stop();
        }

        if (!_timer.IsRunning)
        {
            _timer.Start();
        }
    }

    private static void Beat()
    {
        // A member may leave (or another join) from its own tick: the beat goes to those there when it struck.
        foreach (var member in Members.ToArray())
        {
            if (!member.IsDisposed)
            {
                member.Tick();
            }
        }
    }

    /// <summary>A place on the beat: disposed, it leaves it.</summary>
    public sealed class Pacer : IDisposable
    {
        private readonly Action _tick;
        private bool _fast;

        internal Pacer(Action tick) => _tick = tick;

        /// <summary>60 images a second instead of 30, while it is looked at closely (the open player).</summary>
        public bool Fast
        {
            get => _fast;
            set
            {
                if (value == _fast || IsDisposed)
                {
                    return;
                }

                _fast = value;
                Retime();
            }
        }

        internal bool IsDisposed { get; private set; }

        internal void Tick() => _tick();

        public void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }

            IsDisposed = true;
            Leave(this);
        }
    }
}
