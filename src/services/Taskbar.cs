using System.Runtime.InteropServices;

namespace zip.Services;

// Progress on the taskbar button, and making it light up when something is done.
public static class Taskbar
{
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit(); void AddTab(nint hwnd); void DeleteTab(nint hwnd); void ActivateTab(nint hwnd); void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
        void SetProgressValue(nint hwnd, ulong done, ulong total);
        void SetProgressState(nint hwnd, int state);
    }

    [ComImport, Guid("56fdf344-fd6d-11d0-958a-006097c9a090")]
    private class TaskbarList;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public int Size; public nint Window; public int Flags, Count, Timeout; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    private static ITaskbarList3? _list;

    // Null takes the progress away.
    public static void Progress(nint hwnd, double? fraction)
    {
        if (fraction == null && _list == null) return;
        try
        {
            if (_list == null) { _list = (ITaskbarList3)new TaskbarList(); _list.HrInit(); }
            if (fraction is { } f) _list.SetProgressValue(hwnd, (ulong)(Math.Clamp(f, 0, 1) * 1000), 1000);
            _list.SetProgressState(hwnd, fraction == null ? 0 : 2);
        }
        catch { }
    }

    // Until the window comes to the front.
    public static void Flash(nint hwnd)
    {
        const int All = 3, UntilInFront = 12;
        var info = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = hwnd, Flags = All | UntilInFront, Count = 3 };
        FlashWindowEx(ref info);
    }
}
