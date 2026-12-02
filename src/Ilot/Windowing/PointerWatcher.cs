using System.Diagnostics;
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
    private RectInt32 _area;
    private Action? _left;
    private Action<int, int>? _moved;
    private int _x;
    private int _y;
    private bool _queued;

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
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, Marshal.GetFunctionPointerForDelegate(_callback), NativeMethods.GetModuleHandle(null), 0);
            if (_hook == 0)
            {
                Debug.WriteLine($"[Pointer] Not followed: error {Marshal.GetLastPInvokeError()}");
            }
        }
    }

    public void Stop()
    {
        _left = null;
        _moved = null;
        if (_hook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
    }

    public void Dispose() => Stop();

    /// <summary>Called by Windows for every mouse event, everywhere: it must decide fast, and do nothing else.</summary>
    private unsafe nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && (uint)wParam == NativeMethods.WM_MOUSEMOVE)
        {
            var mouse = (NativeMethods.MouseHookData*)lParam;
            if (_left is { } left)
            {
                bool inside = mouse->X >= _area.X && mouse->X < _area.X + _area.Width
                    && mouse->Y >= _area.Y && mouse->Y < _area.Y + _area.Height;
                if (!inside)
                {
                    _left = null;
                    _dispatcher.TryEnqueue(() => left());
                }
            }
            else if (_moved is not null)
            {
                _x = mouse->X;
                _y = mouse->Y;
                if (!_queued)
                {
                    _queued = true;
                    _dispatcher.TryEnqueue(() =>
                    {
                        _queued = false;
                        _moved?.Invoke(_x, _y);
                    });
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hook, code, wParam, lParam);
    }
}
