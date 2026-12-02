using System.Runtime.InteropServices;

namespace Ilot.Interop;

// UI Automation, just what reading the taskbar takes: its elements (the taskbar of Windows 11 is XAML, its buttons are no
// windows), their kind and where they are; and its Start button, pressed again to put the Start menu away. Each interface lists its methods in their vtable order; those not used are
// placeholders that only keep the slots.

/// <summary>The UI Automation client (CUIAutomation).</summary>
[ComImport]
[Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E")]
internal class CUIAutomation
{
}

[ComImport]
[Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void CompareElements();

    void CompareRuntimeIds();

    void GetRootElement();

    IUIAutomationElement ElementFromHandle(nint hwnd);

    void ElementFromPoint();

    void GetFocusedElement();

    void GetRootElementBuildCache();

    void ElementFromHandleBuildCache();

    void ElementFromPointBuildCache();

    void GetFocusedElementBuildCache();

    void CreateTreeWalker();

    void ControlViewWalker();

    void ContentViewWalker();

    void RawViewWalker();

    void RawViewCondition();

    void ControlViewCondition();

    void ContentViewCondition();

    void CreateCacheRequest();

    IUIAutomationCondition CreateTrueCondition();

    void CreateFalseCondition();

    IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
}

/// <summary>A button that stays pressed or not (the taskbar's Start button: pressed while the Start menu is open).</summary>
[ComImport]
[Guid("94CF8058-9B8D-4AB9-8BFD-4CD0A33C8C70")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTogglePattern
{
    void Toggle();

    int CurrentToggleState();
}

[ComImport]
[Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition
{
}

[ComImport]
[Guid("14314595-B4BC-4055-95F2-58F2E42C9855")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int GetLength();

    IUIAutomationElement GetElement(int index);
}

[ComImport]
[Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();

    void GetRuntimeId();

    IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);

    IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);

    void FindFirstBuildCache();

    void FindAllBuildCache();

    void BuildUpdatedCache();

    void GetCurrentPropertyValue();

    void GetCurrentPropertyValueEx();

    void GetCachedPropertyValue();

    void GetCachedPropertyValueEx();

    void GetCurrentPatternAs();

    void GetCachedPatternAs();

    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetCurrentPattern(int patternId);

    void GetCachedPattern();

    void GetCachedParent();

    void GetCachedChildren();

    void CurrentProcessId();

    int CurrentControlType();

    void CurrentLocalizedControlType();

    void CurrentName();

    void CurrentAcceleratorKey();

    void CurrentAccessKey();

    void CurrentHasKeyboardFocus();

    void CurrentIsKeyboardFocusable();

    void CurrentIsEnabled();

    void CurrentAutomationId();

    void CurrentClassName();

    void CurrentHelpText();

    void CurrentCulture();

    void CurrentIsControlElement();

    void CurrentIsContentElement();

    void CurrentIsPassword();

    void CurrentNativeWindowHandle();

    void CurrentItemType();

    int CurrentIsOffscreen();

    void CurrentOrientation();

    void CurrentFrameworkId();

    void CurrentIsRequiredForForm();

    void CurrentItemStatus();

    NativeMethods.Rect CurrentBoundingRectangle();
}
