using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Ilot.Interop;

namespace Ilot.Windowing;

/// <summary>
/// The thread of the notch's low-level hooks (the mouse's, the keyboard's): one of their own, doing nothing else, so
/// Windows never waits on the UI thread to move the pointer or to hand a key on.
/// </summary>
/// <remarks>
/// Windows calls a low-level hook on the thread that set it, and holds every mouse move and every key, everywhere, until
/// it has answered. On the UI thread, while it laid out a long note or drew the open notch, the pointer stood still and
/// then jumped, and the keys waited. Here it answers at once; what a hook decides to do still goes to the UI thread
/// (its dispatcher), as before. The thread waits in its message loop meanwhile: it costs nothing.
/// </remarks>
internal static class HookThread
{
    private static readonly ConcurrentQueue<Action> Work = new();
    private static readonly Lazy<uint> Thread = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Sets a low-level hook (<c>WH_MOUSE_LL</c>, <c>WH_KEYBOARD_LL</c>) on the hook thread; 0 if refused.</summary>
    public static nint Set(int kind, nint callback, string who) => Run(() =>
    {
        nint hook = NativeMethods.SetWindowsHookEx(kind, callback, NativeMethods.GetModuleHandle(null), 0);
        if (hook == 0)
        {
            Debug.WriteLine($"[{who}] Hook refused: error {Marshal.GetLastPInvokeError()}");
        }

        return hook;
    });

    /// <summary>Removes a hook set by <see cref="Set"/>.</summary>
    public static void Remove(nint hook)
    {
        if (hook != 0)
        {
            Run(() => NativeMethods.UnhookWindowsHookEx(hook));
        }
    }

    /// <summary>Runs <paramref name="work"/> on the hook thread and waits for it (a hook must be set and removed there).</summary>
    private static T Run<T>(Func<T> work)
    {
        uint thread = Thread.Value;
        if (NativeMethods.GetCurrentThreadId() == thread)
        {
            return work();
        }

        T result = default!;
        Exception? failure = null;
        using var done = new ManualResetEventSlim();
        Work.Enqueue(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });
        NativeMethods.PostThreadMessage(thread, NativeMethods.WM_APP, 0, 0);
        done.Wait();
        if (failure is not null)
        {
            throw new InvalidOperationException("Hook thread work failed.", failure);
        }

        return result;
    }

    private static uint Start()
    {
        uint id = 0;
        using var ready = new ManualResetEventSlim();
        var thread = new System.Threading.Thread(() =>
        {
            id = NativeMethods.GetCurrentThreadId();
            NativeMethods.PeekMessage(out _, 0, 0, 0, NativeMethods.PM_NOREMOVE); // Its message queue, before anyone posts.
            ready.Set();
            while (NativeMethods.GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Window == 0 && message.Id == NativeMethods.WM_APP)
                {
                    while (Work.TryDequeue(out var work))
                    {
                        work();
                    }

                    continue;
                }

                NativeMethods.TranslateMessage(in message);
                NativeMethods.DispatchMessage(in message);
            }
        })
        {
            IsBackground = true,
            Name = "Input hooks",
            Priority = ThreadPriority.Highest, // Answers the pointer and the keys first; it is idle otherwise.
        };
        thread.Start();
        ready.Wait();
        return id;
    }
}
