using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Ilot.Interop;
using Ilot.Localization;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Ilot.Quick;

/// <summary>
/// An app in the volume mixer: its sound sessions on the default output (a browser has several: they go together), its
/// name and its program (for its icon), and its volume and mute, set on all of them.
/// </summary>
/// <remarks>
/// What it shows was read with it, off the UI thread (see <see cref="VolumeMixer"/>); a change is shown at once and made on
/// the mixer's own worker, a slider's many moves gathered into the latest one: Windows' audio never holds the notch up.
/// </remarks>
public sealed class MixerApp
{
    private readonly VolumeMixer _mixer;
    private readonly List<AudioSessionControl> _sessions;
    private readonly object _gate = new();
    private double _volume;
    private bool _muted;
    private bool _volumeQueued;
    private bool _muteQueued;
    private bool _released;

    internal MixerApp(VolumeMixer mixer, string name, string? program, bool system, List<AudioSessionControl> sessions)
    {
        _mixer = mixer;
        Name = name;
        Program = program;
        IsSystem = system;
        _sessions = sessions;
        IsPlaying = sessions.Any(session => Safe(() => session.State == AudioSessionState.AudioSessionStateActive));
        _volume = sessions.Max(session => Safe(() => session.SimpleAudioVolume.Volume));
        _muted = sessions.All(session => Safe(() => session.SimpleAudioVolume.Mute));
    }

    public string Name { get; }

    /// <summary>The program's path (its icon); <c>null</c> for the system's sounds, or one that could not be read.</summary>
    public string? Program { get; }

    /// <summary>What it is known by (its program, in lower case: see SoundBooster); <c>null</c> without one.</summary>
    public string? Key => Program?.ToLowerInvariant();

    /// <summary>The system's sounds (notifications…), not an app's.</summary>
    public bool IsSystem { get; }

    /// <summary>Playing when the mixer opened (one of its sessions, at least).</summary>
    public bool IsPlaying { get; }

    /// <summary>Its volume (0 to 1): the loudest of its sessions when read, and the same for all when set.</summary>
    public double Volume
    {
        get
        {
            lock (_gate)
            {
                return _volume;
            }
        }
        set
        {
            lock (_gate)
            {
                _volume = Math.Clamp(value, 0, 1);
                if (_volumeQueued)
                {
                    return; // Not made yet: it will take this one.
                }

                _volumeQueued = true;
            }

            _mixer.Queue(ApplyVolume);
        }
    }

    public bool IsMuted
    {
        get
        {
            lock (_gate)
            {
                return _muted;
            }
        }
        set
        {
            lock (_gate)
            {
                _muted = value;
                if (_muteQueued)
                {
                    return;
                }

                _muteQueued = true;
            }

            _mixer.Queue(ApplyMute);
        }
    }

    /// <summary>On the mixer's worker, like everything that touches the sessions.</summary>
    internal void Release()
    {
        lock (_gate)
        {
            _released = true;
        }

        foreach (var session in _sessions)
        {
            session.Dispose();
        }
    }

    private void ApplyVolume()
    {
        float volume;
        lock (_gate)
        {
            _volumeQueued = false;
            if (_released)
            {
                return;
            }

            volume = (float)_volume;
        }

        foreach (var session in _sessions)
        {
            Safe(() => session.SimpleAudioVolume.Volume = volume);
        }
    }

    private void ApplyMute()
    {
        bool muted;
        lock (_gate)
        {
            _muteQueued = false;
            if (_released)
            {
                return;
            }

            muted = _muted;
        }

        foreach (var session in _sessions)
        {
            Safe(() => session.SimpleAudioVolume.Mute = muted);
        }
    }

    /// <summary>A session that went away meanwhile (the app quit) answers with an error: it is left alone.</summary>
    private static T Safe<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            return default!;
        }
    }

    private static void Safe(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
        }
    }
}

/// <summary>
/// The apps making sound on the default output, as Windows' volume mixer has them: read when the mixer opens (nothing is
/// followed meanwhile), let go of when it closes.
/// </summary>
/// <remarks>
/// Windows' audio answers slowly at times (a few hundred milliseconds when its service is busy, more): it is only ever
/// asked on a worker of the thread pool, one thing after another (<see cref="Queue"/>), never on the UI thread.
/// </remarks>
public sealed class VolumeMixer : IDisposable
{
    private readonly object _gate = new();
    private Task _work = Task.CompletedTask;
    private MMDeviceEnumerator? _devices;
    private MMDevice? _device;
    private List<MixerApp> _apps = [];

    /// <summary>The apps now: the system's sounds first, then those playing, then the others, by name.</summary>
    public Task<IReadOnlyList<MixerApp>> ReadAsync()
    {
        var done = new TaskCompletionSource<IReadOnlyList<MixerApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue(() => done.TrySetResult(Read()));
        return done.Task;
    }

    /// <summary>The mixer closed: its sessions and the output are let go of.</summary>
    public void Release() => Queue(ReleaseAll);

    public void Dispose() => Release();

    /// <summary>Some work on Windows' audio, after what was asked before it, off the UI thread.</summary>
    internal void Queue(Action work)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidOperationException or ArgumentException)
                {
                    Debug.WriteLine($"[Mixer] {ex.Message}");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private IReadOnlyList<MixerApp> Read()
    {
        ReleaseAll();
        try
        {
            _devices = new MMDeviceEnumerator();
            _device = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var manager = _device.AudioSessionManager;
            manager.RefreshSessions();
            var sessions = manager.Sessions;
            int self = Environment.ProcessId;
            var groups = new Dictionary<string, (string Name, string? Program, bool System, List<AudioSessionControl> Sessions)>();
            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.State == AudioSessionState.AudioSessionStateExpired || (int)session.GetProcessID == self)
                {
                    session.Dispose();
                    continue;
                }

                var (key, name, program, system) = Describe(session);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = (name, program, system, []);
                    groups[key] = group;
                }

                group.Sessions.Add(session);
            }

            _apps = [.. groups.Values.Select(group => new MixerApp(this, group.Name, group.Program, group.System, group.Sessions))];
        }
        catch (COMException ex)
        {
            Debug.WriteLine($"[Mixer] Not read: {ex.Message}");
        }

        return [.. _apps
            .OrderByDescending(app => app.IsSystem)
            .ThenByDescending(app => app.IsPlaying)
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private void ReleaseAll()
    {
        foreach (var app in _apps)
        {
            app.Release();
        }

        _apps = [];
        _device?.Dispose();
        _device = null;
        _devices?.Dispose();
        _devices = null;
    }

    /// <summary>A session's app: what groups it (its program), its name, its program's path, whether it is the system's.</summary>
    private static (string Key, string Name, string? Program, bool System) Describe(AudioSessionControl session)
    {
        if (session.IsSystemSoundsSession)
        {
            return ("system", Loc.T("Sons système"), null, true);
        }

        int id = (int)session.GetProcessID;
        string? program = NativeMethods.ProcessPath(id); // Its path only: nothing of the process is read.
        string name = program is not null ? Path.GetFileNameWithoutExtension(program) : "";
        if (name.Length == 0)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                name = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // Gone meanwhile.
            }
        }

        // Its own name for the session, if it gives one ("@…" is a resource reference, not a name), else its program's.
        string given = session.DisplayName ?? "";
        if (given.Length > 0 && !given.StartsWith('@'))
        {
            name = given;
        }
        else if (program is not null && FileVersionInfo.GetVersionInfo(program).FileDescription is { Length: > 0 } description)
        {
            name = Tidy(description);
        }
        else if (name.Length > 0)
        {
            name = Tidy(name);
        }
        else
        {
            name = Loc.T("Application");
        }

        return (program?.ToLowerInvariant() ?? $"process:{id}", name, program, false);
    }

    // What a program's name says about its build, not about it ("VALORANT-Win64-Shipping").
    private static readonly string[] BuildWords = ["win64", "win32", "x64", "x86", "shipping", "release", "root"];

    /// <summary>
    /// A program's name, readable: "VALORANT-Win64-Shipping" is "VALORANT", "WhatsApp.Root" is "WhatsApp", "spotify" is
    /// "Spotify".
    /// </summary>
    internal static string Tidy(string name)
    {
        if (name.Contains(' '))
        {
            return name; // A real name already ("Google Chrome").
        }

        var words = name.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !BuildWords.Contains(word.ToLowerInvariant()))
            .ToList();
        string tidy = words.Count > 0 ? string.Join(' ', words) : name;
        return char.ToUpper(tidy[0]) + tidy[1..];
    }
}
