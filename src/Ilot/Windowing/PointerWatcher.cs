using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Ilot.Interop;
using Windows.Graphics;

namespace Ilot.Windowing;

/// <summary>
/// Follows the pointer where the window gets no mouse: out of an area where it lets the clicks through (the closed
/// notch's pill, drawn back into its handle under the pointer), or everywhere while a shell surface lies over the notch
/// (the Start menu). A low-level mouse hook, installed only meanwhile: it costs nothing while the mouse rests, and
/// nothing at all once removed.
/// </summary>
internal sealed class PointerWatcher : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly NativeMethods.LowLevelMouseProc _callback; // Kept alive: native code holds a pointer to it.
    private nint _hook;

    // Set on the UI thread, read by the hook on its own thread (see HookThread): the area is written before the action
    // that reads it, the place as one value.
    private RectInt32 _area;
    private volatile Action? _left;
    private volatile Action<int, int>? _moved;
    private long _place;
    private int _queued;

    public PointerWatcher(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _callback = OnMouse;
    }

    /// <summary>Calls <paramref name="left"/> once, as soon as the pointer is out of <paramref name="area"/> (physical pixels).</summary>
    public void Watch(RectInt32 area, Action left)
    {
        _area = area;
        _moved = null;
        _left = left;
        Install();
    }

    /// <summary>
    /// Calls <paramref name="moved"/> with where the pointer goes (physical pixels), until <see cref="Stop"/>: on the UI
    /// thread, the latest place only when it moves faster than the thread takes them.
    /// </summary>
    public void Follow(Action<int, int> moved)
    {
        _left = null;
        _moved = moved;
        Install();
    }

    private void Install()
    {
        if (_hook == 0)
        {
            // On the hook thread: the pointer never waits on the UI thread (see HookThread).
            _hook = HookThread.Set(NativeMethods.WH_MOUSE_LL, Marshal.GetFunctionPointerForDelegate(_callback), "Pointer");
        }
    }

    public void Stop()
    {
        _left = null;
        _moved = null;
        HookThread.Remove(_hook);
        _hook = 0;
    }

    public void Dispose() => Stop();

    /// <summary>Called by Windows for every mouse event, everywhere (on the hook thread): it must decide fast, and do nothing else.</summary>
    private unsafe nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (uint)wParam == NativeMethods.WM_MOUSEMOVE)
        {
            var mouse = (NativeMethods.MouseHookData*)lParam;
            if (_left is { } left)
            {
                var area = _area;
                bool inside = mouse->X >= area.X && mouse->X < area.X + area.Width
                    && mouse->Y >= area.Y && mouse->Y < area.Y + area.Height;
                if (!inside)
                {
                    _left = null;
                    _dispatcher.TryEnqueue(() => left());
                }
            }
            else if (_moved is not null)
            {
                Interlocked.Exchange(ref _place, ((long)mouse->X << 32) | (uint)mouse->Y);
                if (Interlocked.Exchange(ref _queued, 1) == 0)
                {
                    _dispatcher.TryEnqueue(() =>
                    {
                        Interlocked.Exchange(ref _queued, 0);
                        long place = Interlocked.Read(ref _place);
                        _moved?.Invoke((int)(place >> 32), (int)place);
                    });
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hook, code, wParam, lParam);
    }
}
