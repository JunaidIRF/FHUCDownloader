using System.Runtime.InteropServices;

namespace FHUCDownloader;

static class NativeMethods
{
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    public const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2;

    // ---- hard drive or SSD: Windows' own "seek penalty" property of the drive a folder is on (no admin rights needed)

    [StructLayout(LayoutKind.Sequential)]
    struct STORAGE_PROPERTY_QUERY { public int PropertyId, QueryType; public byte Additional; }

    [StructLayout(LayoutKind.Sequential)]
    struct DEVICE_SEEK_PENALTY_DESCRIPTOR { public uint Version, Size; [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY input, int inSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR output, int outSize, out int returned, IntPtr overlapped);

    /// <summary>
    /// The folder is on a spinning hard drive (its head has to move to read elsewhere). False for SSDs, and whenever
    /// Windows can't tell (network drives, some USB enclosures): then the usual parallel check is used.
    /// </summary>
    public static bool IsHardDrive(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path))?.TrimEnd('\\');
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            using var h = CreateFile(@"\\.\" + root, 0, 3 /* read | write sharing */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            var q = new STORAGE_PROPERTY_QUERY { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */, QueryType = 0 };
            return DeviceIoControl(h, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref q, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                       out var d, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out _, IntPtr.Zero)
                   && d.IncursSeekPenalty;
        }
        catch { return false; }
    }

    public static void DragWindow(IntPtr hwnd)
    {
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
    }

    public static void BringExistingToFront(string title)
    {
        var h = FindWindow(null, title);
        if (h == IntPtr.Zero) return;
        ShowWindow(h, 9); // SW_RESTORE
        SetForegroundWindow(h);
    }

    /// <summary>Windows 11 rounded corners (ignored on Windows 10).</summary>
    public static void RoundCorners(IntPtr hwnd)
    {
        var pref = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
    }

    /// <summary>Keep the PC awake while downloading (the screen may still turn off).</summary>
    public static void KeepAwake(bool on) =>
        SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); // ES_CONTINUOUS | ES_SYSTEM_REQUIRED

    // ---- taskbar progress -----------------------------------------------------------------
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
        void SetProgressValue(IntPtr hwnd, ulong done, ulong total);
        void SetProgressState(IntPtr hwnd, int state);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    class TaskbarListClass { }

    static ITaskbarList3 taskbar;

    public enum TaskbarState { None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8 }

    public static void TaskbarProgress(IntPtr hwnd, TaskbarState state, double value = 0)
    {
        try
        {
            if (taskbar == null)
            {
                taskbar = (ITaskbarList3)new TaskbarListClass();
                taskbar.HrInit();
            }
            taskbar.SetProgressState(hwnd, (int)state);
            if (state is TaskbarState.Normal or TaskbarState.Paused or TaskbarState.Error)
                taskbar.SetProgressValue(hwnd, (ulong)(Math.Clamp(value, 0, 1) * 1000), 1000);
        }
        catch { /* no taskbar (e.g. some remote sessions): just skip */ }
    }
}
