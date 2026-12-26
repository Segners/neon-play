using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NeonPlay.Services;

public static class Win32Interop
{
    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_NOREPEAT = 0x4000;

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    public static void ApplyWindowCaptureShield(IntPtr hwnd, bool excludeFromCapture)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            SetWindowDisplayAffinity(hwnd, excludeFromCapture ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch { }
    }

    public static void ApplyModernDarkWindowFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
        }
        catch { }
    }

    public static void MakeOverlayClickThrough(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    public static bool IsProcessRunning(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static bool IsSteamOwnProcess(string exeName) =>
        exeName.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
        exeName.Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase) ||
        exeName.StartsWith("gameoverlayui", StringComparison.OrdinalIgnoreCase);

    public static bool ProcessHasSteamOverlay(uint pid)
    {
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;

        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (Module32FirstW(snap, ref me))
            {
                do
                {
                    if (me.szModule.Equals("gameoverlayrenderer64.dll", StringComparison.OrdinalIgnoreCase) ||
                        me.szModule.Equals("gameoverlayrenderer.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                } while (Module32NextW(snap, ref me));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return false;
    }

    public static uint FindGameOverlayPid()
    {
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;

        uint selfPid = (uint)Environment.ProcessId;
        int currentSession = Process.GetCurrentProcess().SessionId;
        uint bestPid = 0;
        DateTime bestStart = DateTime.MinValue;

        try
        {
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref pe))
            {
                do
                {
                    uint pid = pe.th32ProcessID;
                    if (pid is 0 or 4 || pid == selfPid || IsSteamOwnProcess(pe.szExeFile))
                        continue;

                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        if (proc.SessionId != currentSession) continue;
                        if (!ProcessHasSteamOverlay(pid)) continue;

                        DateTime st = DateTime.MinValue;
                        try { st = proc.StartTime; } catch { }
                        if (bestPid == 0 || st >= bestStart)
                        {
                            bestPid = pid;
                            bestStart = st;
                        }
                    }
                    catch { }
                } while (Process32NextW(snap, ref pe));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return bestPid;
    }

    public static bool IsGameWindowInFront()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        return ProcessHasSteamOverlay(pid);
    }

    public static bool BringGameWindowToFront()
    {
        uint gamePid = FindGameOverlayPid();
        if (gamePid == 0) return false;

        IntPtr foundHwnd = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4) != IntPtr.Zero) // GW_OWNER = 4
                return true;

            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;

            if (!IsIconic(hwnd))
            {
                if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top)
                    return true;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == gamePid)
            {
                foundHwnd = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (foundHwnd == IntPtr.Zero) return false;
        if (IsIconic(foundHwnd)) ShowWindow(foundHwnd, 9); // SW_RESTORE
        return SetForegroundWindow(foundHwnd);
    }

    public static int RunScreenSharePlaceholder(string token)
    {
        // Token format: "<ownerPid>-<runIndex>"
        string[] parts = token.Split('-');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int ownerPid) || !ulong.TryParse(parts[1], out ulong runIdx))
            return 2;

        try
        {
            using var owner = Process.GetProcessById(ownerPid);
            string evtName = $@"Local\NeonPlay-ScreenShare-{ownerPid}-{runIdx}";
            using var stopEvt = new EventWaitHandle(false, EventResetMode.ManualReset, evtName);

            while (!owner.HasExited)
            {
                if (stopEvt.WaitOne(250))
                    break;
            }
        }
        catch { }
        return 0;
    }
}
