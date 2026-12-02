using System.Diagnostics;
using System.Runtime.InteropServices;
using Ilot.Interop;

namespace Ilot.Windowing;

/// <summary>
/// The Start menu, put away as its button on the taskbar does when pressed once more: through UI Automation, as a screen
/// reader presses it (no key, no click). Only while the button says the menu is open: it never opens it.
/// </summary>
/// <remarks>
/// While the menu is open, Windows lets no app take the foreground from it (<c>SetForegroundWindow</c> refused, its input
/// not shared: access denied), so the notch cannot have the keyboard. Once it is gone, Windows gives the foreground back
/// to the app it came over, which shares as usual.
/// </remarks>
internal static class StartMenu
{
    private const int Descendants = 4; // TreeScope_Descendants.
    private const int AutomationIdProperty = 30011; // UIA_AutomationIdPropertyId.
    private const int TogglePattern = 10015; // UIA_TogglePatternId.
    private const int Pressed = 1; // ToggleState_On.

    /// <summary>
    /// Puts the Start menu away if a taskbar's Start button says it is open; <c>true</c> if one did. It asks the taskbar
    /// (another process, maybe slow): off the UI thread.
    /// </summary>
    public static Task<bool> CloseAsync() => Task.Run(Close);

    private static bool Close()
    {
        IUIAutomation? automation = null;
        try
        {
            automation = (IUIAutomation)new CUIAutomation();
            var startButton = automation.CreatePropertyCondition(AutomationIdProperty, "StartButton");
            foreach (nint tray in TaskbarSpots.All())
            {
                if (automation.ElementFromHandle(tray).FindFirst(Descendants, startButton)?.GetCurrentPattern(TogglePattern)
                        is IUIAutomationTogglePattern toggle
                    && toggle.CurrentToggleState() == Pressed)
                {
                    toggle.Toggle();
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            // Whatever the taskbar answers (gone, busy, access denied…): the menu stays, nothing else happens.
            Debug.WriteLine($"[Start] Not put away: {ex.Message}");
        }
        finally
        {
            if (automation is not null)
            {
                Marshal.ReleaseComObject(automation);
            }
        }

        return false;
    }
}
