using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace NeonPlay.Core;

public sealed unsafe class RemoteClientManagerProxy
{
    public NamedVTableProxy VTable { get; } = new();
    public int EngineSlot { get; set; } = -1;

    public bool IsReady => VTable.IsBound && VTable.Has("BCreateRemotePlayInviteAndSession");

    public bool BCreateRemotePlayInviteAndSession(RemotePlayPlayer_t player, uint appId)
    {
        IntPtr fn = VTable.GetFunctionPtr("BCreateRemotePlayInviteAndSession");
        if (fn == IntPtr.Zero) return false;

        byte* buf = stackalloc byte[64];
        var pAligned = (RemotePlayPlayer_t*)(((nuint)buf + 15) & ~(nuint)15);
        *pAligned = player;

        var call = (delegate* unmanaged[Cdecl]<IntPtr, RemotePlayPlayer_t*, uint, byte>)fn;
        return call(VTable.Instance, pAligned, appId) != 0;
    }

    public void CancelRemotePlayInviteAndSession(RemotePlayPlayer_t player)
    {
        IntPtr fn = VTable.GetFunctionPtr("CancelRemotePlayInviteAndSession");
        if (fn == IntPtr.Zero)
        {
            int bc = VTable.IndexOf("BCreateRemotePlayInviteAndSession");
            int jn = VTable.IndexOf("JoinRemotePlaySession");
            if (bc >= 0 && jn == bc + 2)
                fn = VTable.GetFunctionPtr(bc + 1);
        }
        if (fn == IntPtr.Zero) return;

        byte* buf = stackalloc byte[64];
        var pAligned = (RemotePlayPlayer_t*)(((nuint)buf + 15) & ~(nuint)15);
        *pAligned = player;

        var call = (delegate* unmanaged[Cdecl]<IntPtr, RemotePlayPlayer_t*, void>)fn;
        call(VTable.Instance, pAligned);
    }

    public void StopStreamingSession(uint sessionId)
    {
        IntPtr fn = VTable.GetFunctionPtr("StopStreamingSession");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, uint, void>)fn)(VTable.Instance, sessionId);
    }

    public bool BIsStreamingSessionActive()
    {
        IntPtr fn = VTable.GetFunctionPtr("BIsStreamingSessionActive");
        if (fn == IntPtr.Zero) return false;
        return ((delegate* unmanaged[Cdecl]<IntPtr, byte>)fn)(VTable.Instance) != 0;
    }

    public bool BStreamingDesktopToRemotePlayTogetherEnabled()
    {
        IntPtr fn = VTable.GetFunctionPtr("BStreamingDesktopToRemotePlayTogetherEnabled");
        if (fn == IntPtr.Zero) return false;
        return ((delegate* unmanaged[Cdecl]<IntPtr, byte>)fn)(VTable.Instance) != 0;
    }

    public void SetStreamingDesktopToRemotePlayTogetherEnabled(bool enabled)
    {
        IntPtr fn = VTable.GetFunctionPtr("SetStreamingDesktopToRemotePlayTogetherEnabled");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, byte, void>)fn)(VTable.Instance, enabled ? (byte)1 : (byte)0);
    }

    public uint GetLocalRemotePlayTogetherGroupID(uint appId = 0)
    {
        IntPtr fn = VTable.GetFunctionPtr("GetLocalRemotePlayTogetherGroupID");
        if (fn == IntPtr.Zero) return 0;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint>)fn)(VTable.Instance, appId);
    }

    public uint GetRemotePlayTogetherGroupIDForOverlayPID(uint pid)
    {
        IntPtr fn = VTable.GetFunctionPtr("GetRemotePlayTogetherGroupIDForOverlayPID");
        if (fn == IntPtr.Zero) return 0;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint>)fn)(VTable.Instance, pid);
    }

    public bool BCreateRemotePlayGroup(uint appId = 0)
    {
        IntPtr fn = VTable.GetFunctionPtr("BCreateRemotePlayGroup");
        if (fn == IntPtr.Zero) return false;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint, byte>)fn)(VTable.Instance, appId) != 0;
    }

    public uint GetAvailableRemotePlayTogetherGuestID(uint groupId)
    {
        IntPtr fn = VTable.GetFunctionPtr("GetAvailableRemotePlayTogetherGuestID");
        if (fn == IntPtr.Zero) return 0;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint>)fn)(VTable.Instance, groupId);
    }

    public void DisbandRemotePlayTogetherGroup(uint groupId)
    {
        IntPtr fn = VTable.GetFunctionPtr("DisbandRemotePlayTogetherGroup");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, uint, void>)fn)(VTable.Instance, groupId);
    }

    public bool SetPerUserKeyboardInputEnabled(RemotePlayPlayer_t player, bool enabled)
        => CallPlayerBool("SetPerUserKeyboardInputEnabled", player, enabled);

    public bool SetPerUserMouseInputEnabled(RemotePlayPlayer_t player, bool enabled)
        => CallPlayerBool("SetPerUserMouseInputEnabled", player, enabled);

    public bool SetPerUserControllerInputEnabled(RemotePlayPlayer_t player, bool enabled)
        => CallPlayerBool("SetPerUserControllerInputEnabled", player, enabled);

    private bool CallPlayerBool(string methodName, RemotePlayPlayer_t player, bool enabled)
    {
        IntPtr fn = VTable.GetFunctionPtr(methodName);
        if (fn == IntPtr.Zero) return false;

        byte* buf = stackalloc byte[64];
        var pAligned = (RemotePlayPlayer_t*)(((nuint)buf + 15) & ~(nuint)15);
        *pAligned = player;

        ((delegate* unmanaged[Cdecl]<IntPtr, RemotePlayPlayer_t*, byte, void>)fn)(
            VTable.Instance, pAligned, enabled ? (byte)1 : (byte)0);
        return true;
    }

    public void OnRemotePlayUIMovedController()
    {
        IntPtr fn = VTable.GetFunctionPtr("OnRemotePlayUIMovedController");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, void>)fn)(VTable.Instance);
    }
}

public sealed unsafe class ShortcutsProxy
{
    public NamedVTableProxy VTable { get; } = new();
    public int EngineSlot { get; set; } = -1;

    public bool CanAddTemporary =>
        VTable.IsBound &&
        VTable.Has("AddTemporaryShortcut") &&
        VTable.Has("SetShortcutCommandLine") &&
        VTable.Has("SetShortcutStartDir") &&
        VTable.Has("RemoveShortcut");

    public uint AddTemporaryShortcut(string name, string exePath, string iconPath = "")
    {
        IntPtr fn = VTable.GetFunctionPtr("AddTemporaryShortcut");
        if (fn == IntPtr.Zero) return 0;

        byte[] bName = Encoding.UTF8.GetBytes(name + '\0');
        byte[] bExe = Encoding.UTF8.GetBytes(exePath + '\0');
        byte[] bIcon = Encoding.UTF8.GetBytes(iconPath + '\0');
        fixed (byte* pName = bName)
        fixed (byte* pExe = bExe)
        fixed (byte* pIcon = bIcon)
        {
            return ((delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, byte*, uint>)fn)(
                VTable.Instance, pName, pExe, pIcon);
        }
    }

    public void SetShortcutCommandLine(uint appId, string cmdLine)
    {
        IntPtr fn = VTable.GetFunctionPtr("SetShortcutCommandLine");
        if (fn == IntPtr.Zero) return;

        byte[] bCmd = Encoding.UTF8.GetBytes(cmdLine + '\0');
        fixed (byte* pCmd = bCmd)
        {
            ((delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, void>)fn)(VTable.Instance, appId, pCmd);
        }
    }

    public void SetShortcutStartDir(uint appId, string startDir)
    {
        IntPtr fn = VTable.GetFunctionPtr("SetShortcutStartDir");
        if (fn == IntPtr.Zero) return;

        byte[] bDir = Encoding.UTF8.GetBytes(startDir + '\0');
        fixed (byte* pDir = bDir)
        {
            ((delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, void>)fn)(VTable.Instance, appId, pDir);
        }
    }

    public void RemoveShortcut(uint appId)
    {
        IntPtr fn = VTable.GetFunctionPtr("RemoveShortcut");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, uint, void>)fn)(VTable.Instance, appId);
    }
}

public sealed unsafe class ControllerSerializedProxy
{
    public NamedVTableProxy VTable { get; } = new();
    public int EngineSlot { get; set; } = -1;

    public bool CanMove =>
        VTable.IsBound &&
        VTable.Has("GetGamepadIndexChangeCounter") &&
        VTable.Has("BSwapGamepadIndex");

    public uint GetGamepadIndexChangeCounter()
    {
        IntPtr fn = VTable.GetFunctionPtr("GetGamepadIndexChangeCounter");
        if (fn == IntPtr.Zero) return 0;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint>)fn)(VTable.Instance);
    }

    public bool BSwapGamepadIndex(uint counter, int slotA, int slotB)
    {
        IntPtr fn = VTable.GetFunctionPtr("BSwapGamepadIndex");
        if (fn == IntPtr.Zero) return false;
        return ((delegate* unmanaged[Cdecl]<IntPtr, uint, int, int, byte>)fn)(VTable.Instance, counter, slotA, slotB) != 0;
    }

    public int GetControllerIndexForGamepadIndex(int slot)
    {
        IntPtr fn = VTable.GetFunctionPtr("GetControllerIndexForGamepadIndex");
        if (fn == IntPtr.Zero) return -1;
        return ((delegate* unmanaged[Cdecl]<IntPtr, int, int>)fn)(VTable.Instance, slot);
    }

    public void IdentifyControllerRumbleEffect(int controllerIndex)
    {
        IntPtr fn = VTable.GetFunctionPtr("IdentifyControllerRumbleEffect");
        if (fn == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, int, void>)fn)(VTable.Instance, controllerIndex);
    }
}

public sealed unsafe class SteamClientBridge : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    private IntPtr _hSteamClientDll;
    private delegate* unmanaged[Cdecl]<byte*, int*, IntPtr> _fnCreateInterface;
    private delegate* unmanaged[Cdecl]<int, CallbackMsg_t*, byte> _fnBGetCallback;
    private delegate* unmanaged[Cdecl]<int, void> _fnFreeLastCallback;

    private int _hPipe;
    private int _hUser;
    private bool _runningCallbacks;
    private bool _shuttingDown;

    public IntPtr SteamClient { get; private set; }
    public IntPtr SteamUser { get; private set; }
    public IntPtr SteamFriends { get; private set; }
    public IntPtr SteamUtils { get; private set; }
    public IntPtr SteamApps001 { get; private set; }
    public IntPtr SteamRemotePlay { get; private set; }
    public IntPtr ClientEngine { get; private set; }

    public RemoteClientManagerProxy RemoteManager { get; } = new();
    public ShortcutsProxy Shortcuts { get; } = new();
    public ControllerSerializedProxy Controllers { get; } = new();

    public string SteamDirectory { get; private set; } = string.Empty;
    public ESteamInitStatus Status { get; private set; } = ESteamInitStatus.SteamNotRunning;
    public bool IsInitialized { get; private set; }

    public event Action<int, IntPtr, int>? OnSteamCallback;

    private readonly Dictionary<ulong, BitmapSource> _avatarCache = new();

    public static bool IsSteamProcessRunning()
    {
        try
        {
            using var ap = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            if (ap?.GetValue("pid") is int pid && pid > 0)
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                if (!p.HasExited) return true;
            }
        }
        catch { }

        try
        {
            return System.Diagnostics.Process.GetProcessesByName("steam").Length > 0;
        }
        catch
        {
            return true; // If process enumeration is restricted, allow pipe attempt
        }
    }

    public static string? LocateSteamDirectory()
    {
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string? p = hkcu?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(p))
            {
                string norm = p.Replace('/', '\\');
                if (Directory.Exists(norm)) return norm;
            }
        }
        catch { }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            string? p = hklm?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) return p;
        }
        catch { }

        string defaultPath = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(defaultPath) ? defaultPath : null;
    }

    public bool LoadDllAndDiscoverSlots(out Dictionary<string, int> discoveredSlots)
    {
        discoveredSlots = new Dictionary<string, int>();
        string? dir = LocateSteamDirectory();
        if (string.IsNullOrEmpty(dir))
        {
            Status = ESteamInitStatus.SteamNotFound;
            return false;
        }
        SteamDirectory = dir;

        // Clean up any leftover steam_appid.txt next to executable so Steam doesn't treat us as a game
        try
        {
            string appIdTxt = Path.Combine(AppContext.BaseDirectory, "steam_appid.txt");
            if (File.Exists(appIdTxt)) File.Delete(appIdTxt);
        }
        catch { }

        discoveredSlots = SteamVTableScanner.DiscoverEngineSlotsFromSteamUi(dir);

        if (_hSteamClientDll == IntPtr.Zero)
        {
            string dllPath = Path.Combine(dir, "steamclient64.dll");
            if (!File.Exists(dllPath))
            {
                Status = ESteamInitStatus.SteamNotFound;
                return false;
            }

            SetDllDirectoryW(dir);
            _hSteamClientDll = LoadLibraryW(dllPath);
            if (_hSteamClientDll == IntPtr.Zero)
            {
                Status = ESteamInitStatus.SteamNotFound;
                return false;
            }

            IntPtr pCreate = GetProcAddress(_hSteamClientDll, "CreateInterface");
            IntPtr pGetCb = GetProcAddress(_hSteamClientDll, "Steam_BGetCallback");
            IntPtr pFreeCb = GetProcAddress(_hSteamClientDll, "Steam_FreeLastCallback");

            if (pCreate == IntPtr.Zero || pGetCb == IntPtr.Zero || pFreeCb == IntPtr.Zero)
            {
                Status = ESteamInitStatus.MethodsMissing;
                return false;
            }

            _fnCreateInterface = (delegate* unmanaged[Cdecl]<byte*, int*, IntPtr>)pCreate;
            _fnBGetCallback = (delegate* unmanaged[Cdecl]<int, CallbackMsg_t*, byte>)pGetCb;
            _fnFreeLastCallback = (delegate* unmanaged[Cdecl]<int, void>)pFreeCb;
        }

        return true;
    }

    public bool ProbeOfflineVTables(Dictionary<string, int> uiSlots, out string report)
    {
        var sb = new StringBuilder();
        IntPtr engine = CreateInterface("CLIENTENGINE_INTERFACE_VERSION005");
        sb.AppendLine($"Offline_ClientEnginePtr: 0x{engine.ToInt64():X}");
        if (engine == IntPtr.Zero)
        {
            report = sb.ToString();
            return false;
        }

        int rcmSlot = uiSlots.GetValueOrDefault("GetIClientRemoteClientManager", 56);
        if (SteamVTableScanner.CallEnginePipeGetter(engine, rcmSlot, 1, out IntPtr rcmPtr) ||
            SteamVTableScanner.CallEnginePipeGetter(engine, rcmSlot, 0, out rcmPtr))
        {
            var proxy = new NamedVTableProxy();
            proxy.Bind(rcmPtr, "Offline_IClientRemoteClientManager");
            sb.AppendLine($"Offline_RCM_ResolvedCount: {proxy.Methods.Count}");
            foreach (string m in new[]
            {
                "BCreateRemotePlayInviteAndSession",
                "CancelRemotePlayInviteAndSession",
                "BCreateRemotePlayGroup",
                "GetLocalRemotePlayTogetherGroupID",
                "GetRemotePlayTogetherGroupIDForOverlayPID",
                "GetAvailableRemotePlayTogetherGuestID",
                "DisbandRemotePlayTogetherGroup",
                "SetPerUserKeyboardInputEnabled",
                "SetPerUserMouseInputEnabled",
                "SetPerUserControllerInputEnabled",
                "SetStreamingDesktopToRemotePlayTogetherEnabled",
                "BStreamingDesktopToRemotePlayTogetherEnabled",
                "BIsStreamingSessionActive",
                "StopStreamingSession",
                "OnRemotePlayUIMovedController"
            })
            {
                sb.AppendLine($"  RCM[{m}] => vtable slot #{proxy.IndexOf(m)}");
            }
        }

        if (uiSlots.TryGetValue("GetIClientControllerSerialized", out int ctrlSlot))
        {
            if (SteamVTableScanner.CallEnginePipeGetter(engine, ctrlSlot, 1, out IntPtr ctrlPtr) ||
                SteamVTableScanner.CallEnginePipeGetter(engine, ctrlSlot, 0, out ctrlPtr))
            {
                var cProxy = new NamedVTableProxy();
                cProxy.Bind(ctrlPtr, "Offline_IClientControllerSerialized");
                sb.AppendLine($"Offline_ControllerSerialized_ResolvedCount: {cProxy.Methods.Count}");
                foreach (string m in new[]
                {
                    "GetGamepadIndexChangeCounter",
                    "BSwapGamepadIndex",
                    "GetControllerIndexForGamepadIndex",
                    "IdentifyControllerRumbleEffect"
                })
                {
                    sb.AppendLine($"  Controller[{m}] => vtable slot #{cProxy.IndexOf(m)}");
                }
            }
        }

        report = sb.ToString().TrimEnd();
        return true;
    }

    public bool TryInitialize()
    {
        if (IsInitialized) return true;

        if (!LoadDllAndDiscoverSlots(out var uiSlots))
            return false;

        Status = ESteamInitStatus.SteamNotRunning;

        if (!IsSteamProcessRunning())
            return false;

        if (SteamClient == IntPtr.Zero)
        {
            SteamClient = CreateInterface("SteamClient019");
            if (SteamClient == IntPtr.Zero) return false;
        }

        _hPipe = CallVtInt(SteamClient, 0); // CreateSteamPipe
        if (_hPipe == 0) return false;

        _hUser = CallVtInt(SteamClient, 2, _hPipe); // ConnectToGlobalUser
        if (_hUser == 0)
        {
            Status = ESteamInitStatus.NotSignedIn;
            CallVtByteInt(SteamClient, 1, _hPipe); // BReleaseSteamPipe
            _hPipe = 0;
            return false;
        }

        Status = ESteamInitStatus.MethodsMissing;

        SteamUser = GetClientSubInterface(SteamClient, 5, _hUser, _hPipe, "SteamUser019");
        SteamFriends = GetClientSubInterface(SteamClient, 8, _hUser, _hPipe, "SteamFriends015");
        SteamUtils = GetPipeSubInterface(SteamClient, 9, _hPipe, "SteamUtils009");
        if (SteamUser == IntPtr.Zero || SteamFriends == IntPtr.Zero || SteamUtils == IntPtr.Zero)
            return false;

        SteamApps001 = GetClientSubInterface(SteamClient, 15, _hUser, _hPipe, "STEAMAPPS_INTERFACE_VERSION001");
        SteamRemotePlay = GetClientSubInterface(SteamClient, 40, _hUser, _hPipe, "STEAMREMOTEPLAY_INTERFACE_VERSION001");

        ClientEngine = CreateInterface("CLIENTENGINE_INTERFACE_VERSION005");
        if (ClientEngine == IntPtr.Zero) return false;

        // Layer 1 + Layer 2 Dual Self-Healing Resolution for IClientRemoteClientManager:
        int rcmSlot = uiSlots.GetValueOrDefault("GetIClientRemoteClientManager", 56);
        if (!TryBindRemoteManager(rcmSlot) && rcmSlot != 56)
            TryBindRemoteManager(56);

        if (!RemoteManager.IsReady)
        {
            SteamVTableScanner.Log("[Init] Échec de liaison IClientRemoteClientManager (BCreateRemotePlayInviteAndSession manquant).");
            return false;
        }

        // Bind IClientShortcuts (Temporary Non-Steam Shortcuts & Screen Share)
        int shortcutsSlot = uiSlots.GetValueOrDefault("GetIClientShortcuts", 58);
        if (!TryBindShortcuts(shortcutsSlot) && shortcutsSlot != 58)
            TryBindShortcuts(58);

        // Bind IClientControllerSerialized (Controller Slot Reordering & Rumble)
        if (uiSlots.TryGetValue("GetIClientControllerSerialized", out int ctrlSlot))
        {
            if (SteamVTableScanner.CallEnginePipeGetter(ClientEngine, ctrlSlot, _hPipe, out IntPtr ctrlPtr))
            {
                Controllers.EngineSlot = ctrlSlot;
                Controllers.VTable.Bind(ctrlPtr, "IClientControllerSerialized");
            }
        }

        Status = ESteamInitStatus.Ok;
        IsInitialized = true;
        SteamVTableScanner.Log($"[Init] Connecté à Steam avec succès ! User={GetMyPersonaName()} ({GetMySteamID().Value})");
        return true;
    }

    private bool TryBindRemoteManager(int slot)
    {
        if (SteamVTableScanner.CallEnginePipeGetter(ClientEngine, slot, _hPipe, out IntPtr rcmPtr))
        {
            RemoteManager.EngineSlot = slot;
            RemoteManager.VTable.Bind(rcmPtr, "IClientRemoteClientManager");
            return RemoteManager.IsReady;
        }
        return false;
    }

    private bool TryBindShortcuts(int slot)
    {
        if (SteamVTableScanner.CallEngineUserPipeGetter(ClientEngine, slot, _hUser, _hPipe, out IntPtr scPtr))
        {
            Shortcuts.EngineSlot = slot;
            Shortcuts.VTable.Bind(scPtr, "IClientShortcuts");
            return Shortcuts.CanAddTemporary;
        }
        return false;
    }

    public void RunCallbacks()
    {
        if (!IsInitialized || _shuttingDown || _runningCallbacks || _hPipe == 0) return;
        _runningCallbacks = true;
        try
        {
            CallbackMsg_t msg;
            int safety = 0;
            while (_fnBGetCallback(_hPipe, &msg) != 0 && safety++ < 256)
            {
                try
                {
                    OnSteamCallback?.Invoke(msg.CallbackId, msg.ParamPtr, msg.ParamSize);
                }
                finally
                {
                    _fnFreeLastCallback(_hPipe);
                }
            }
        }
        finally
        {
            _runningCallbacks = false;
        }
    }

    // --- Public Steam API wrappers ---

    public bool IsLoggedOn() =>
        SteamUser != IntPtr.Zero && CallVtByte(SteamUser, 1) != 0;

    public CSteamID GetMySteamID()
    {
        if (SteamUser == IntPtr.Zero) return default;
        ulong ret = 0;
        IntPtr fn = GetVt(SteamUser, 2);
        ((delegate* unmanaged[Cdecl]<IntPtr, ulong*, ulong*>)fn)(SteamUser, &ret);
        return new CSteamID(ret);
    }

    public string GetMyPersonaName() =>
        SteamFriends == IntPtr.Zero ? "" : PtrToUtf8(((delegate* unmanaged[Cdecl]<IntPtr, byte*>)GetVt(SteamFriends, 0))(SteamFriends));

    public EPersonaState GetMyPersonaState() =>
        SteamFriends == IntPtr.Zero ? EPersonaState.Offline : (EPersonaState)CallVtInt(SteamFriends, 2);

    public int GetFriendCount(int flags = 0x04) =>
        SteamFriends == IntPtr.Zero ? 0 : CallVtInt(SteamFriends, 3, flags);

    public CSteamID GetFriendByIndex(int index, int flags = 0x04)
    {
        if (SteamFriends == IntPtr.Zero) return default;
        ulong ret = 0;
        IntPtr fn = GetVt(SteamFriends, 4);
        ((delegate* unmanaged[Cdecl]<IntPtr, ulong*, int, int, ulong*>)fn)(SteamFriends, &ret, index, flags);
        return new CSteamID(ret);
    }

    public int GetFriendRelationship(CSteamID id) =>
        SteamFriends == IntPtr.Zero ? 0 : ((delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)GetVt(SteamFriends, 5))(SteamFriends, id.Value);

    public EPersonaState GetFriendPersonaState(CSteamID id) =>
        SteamFriends == IntPtr.Zero ? EPersonaState.Offline : (EPersonaState)((delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)GetVt(SteamFriends, 6))(SteamFriends, id.Value);

    public string GetFriendPersonaName(CSteamID id) =>
        SteamFriends == IntPtr.Zero ? "" : PtrToUtf8(((delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*>)GetVt(SteamFriends, 7))(SteamFriends, id.Value));

    public string GetPlayerNickname(CSteamID id) =>
        SteamFriends == IntPtr.Zero ? "" : PtrToUtf8(((delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*>)GetVt(SteamFriends, 11))(SteamFriends, id.Value));

    public bool GetFriendGamePlayed(CSteamID id, out FriendGameInfo_t info)
    {
        info = default;
        if (SteamFriends == IntPtr.Zero) return false;
        fixed (FriendGameInfo_t* pInfo = &info)
        {
            IntPtr fn = GetVt(SteamFriends, 8);
            return ((delegate* unmanaged[Cdecl]<IntPtr, ulong, FriendGameInfo_t*, byte>)fn)(SteamFriends, id.Value, pInfo) != 0;
        }
    }

    public void RequestUserInformation(CSteamID id, bool nameOnly)
    {
        if (SteamFriends == IntPtr.Zero) return;
        ((delegate* unmanaged[Cdecl]<IntPtr, ulong, byte, byte>)GetVt(SteamFriends, 37))(
            SteamFriends, id.Value, nameOnly ? (byte)1 : (byte)0);
    }

    public bool ReplyToFriendMessage(CSteamID friendId, string message)
    {
        if (SteamFriends == IntPtr.Zero || string.IsNullOrEmpty(message)) return false;
        byte[] utf8 = Encoding.UTF8.GetBytes(message + '\0');
        fixed (byte* pMsg = utf8)
        {
            IntPtr fn = GetVt(SteamFriends, 65);
            return ((delegate* unmanaged[Cdecl]<IntPtr, ulong, byte*, byte>)fn)(SteamFriends, friendId.Value, pMsg) != 0;
        }
    }

    public string GetAppDataName(uint appId)
    {
        if (SteamApps001 == IntPtr.Zero || appId == 0) return string.Empty;
        byte* buf = stackalloc byte[256];
        foreach (string key in new[] { "name", "common/name" })
        {
            byte[] kBytes = Encoding.ASCII.GetBytes(key + '\0');
            fixed (byte* pKey = kBytes)
            {
                IntPtr fn = GetVt(SteamApps001, 0);
                int len = ((delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, byte*, int, int>)fn)(
                    SteamApps001, appId, pKey, buf, 256);
                if (len > 0 && buf[0] != 0)
                {
                    buf[255] = 0;
                    return PtrToUtf8(buf);
                }
            }
        }
        return string.Empty;
    }

    // --- ISteamRemotePlay001 ---
    public uint GetRemotePlaySessionCount() =>
        SteamRemotePlay == IntPtr.Zero ? 0 : ((delegate* unmanaged[Cdecl]<IntPtr, uint>)GetVt(SteamRemotePlay, 0))(SteamRemotePlay);

    public uint GetRemotePlaySessionID(int index) =>
        SteamRemotePlay == IntPtr.Zero ? 0 : ((delegate* unmanaged[Cdecl]<IntPtr, int, uint>)GetVt(SteamRemotePlay, 1))(SteamRemotePlay, index);

    public CSteamID GetRemotePlaySessionSteamID(uint sessionId)
    {
        if (SteamRemotePlay == IntPtr.Zero) return default;
        ulong ret = 0;
        IntPtr fn = GetVt(SteamRemotePlay, 2);
        ((delegate* unmanaged[Cdecl]<IntPtr, ulong*, uint, ulong*>)fn)(SteamRemotePlay, &ret, sessionId);
        return new CSteamID(ret);
    }

    public string GetRemotePlaySessionClientName(uint sessionId) =>
        SteamRemotePlay == IntPtr.Zero ? "" : PtrToUtf8(((delegate* unmanaged[Cdecl]<IntPtr, uint, byte*>)GetVt(SteamRemotePlay, 3))(SteamRemotePlay, sessionId));

    public ESteamDeviceFormFactor GetRemotePlaySessionFormFactor(uint sessionId) =>
        SteamRemotePlay == IntPtr.Zero ? ESteamDeviceFormFactor.Unknown :
        (ESteamDeviceFormFactor)((delegate* unmanaged[Cdecl]<IntPtr, uint, int>)GetVt(SteamRemotePlay, 4))(SteamRemotePlay, sessionId);

    public (int Width, int Height) GetRemotePlaySessionResolution(uint sessionId)
    {
        if (SteamRemotePlay == IntPtr.Zero) return (0, 0);
        int w = 0, h = 0;
        IntPtr fn = GetVt(SteamRemotePlay, 5);
        byte ok = ((delegate* unmanaged[Cdecl]<IntPtr, uint, int*, int*, byte>)fn)(SteamRemotePlay, sessionId, &w, &h);
        return ok != 0 ? (w, h) : (0, 0);
    }

    // --- Avatars via ISteamUtils009 ---
    public void InvalidateAvatar(ulong steamId) => _avatarCache.Remove(steamId);

    public BitmapSource? GetAvatarBitmap(CSteamID id)
    {
        if (SteamFriends == IntPtr.Zero || SteamUtils == IntPtr.Zero || id.AccountId == 0)
            return null;

        if (_avatarCache.TryGetValue(id.Value, out var cached))
            return cached;

        int handle = ((delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)GetVt(SteamFriends, 35))(SteamFriends, id.Value); // Medium 64x64
        if (handle <= 0)
            handle = ((delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)GetVt(SteamFriends, 34))(SteamFriends, id.Value); // Small 32x32
        if (handle <= 0) return null;

        uint w = 0, h = 0;
        IntPtr fnSize = GetVt(SteamUtils, 5);
        if (((delegate* unmanaged[Cdecl]<IntPtr, int, uint*, uint*, byte>)fnSize)(SteamUtils, handle, &w, &h) == 0 || w == 0 || h == 0 || w > 512 || h > 512)
            return null;

        int byteCount = (int)(w * h * 4);
        byte[] rgba = new byte[byteCount];
        fixed (byte* pRgba = rgba)
        {
            IntPtr fnData = GetVt(SteamUtils, 6);
            if (((delegate* unmanaged[Cdecl]<IntPtr, int, byte*, int, byte>)fnData)(SteamUtils, handle, pRgba, byteCount) == 0)
                return null;
        }

        // Convert RGBA -> BGRA32 for WPF
        for (int i = 0; i < byteCount; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }

        var bmp = BitmapSource.Create((int)w, (int)h, 96, 96, PixelFormats.Bgra32, null, rgba, (int)w * 4);
        bmp.Freeze();
        _avatarCache[id.Value] = bmp;
        return bmp;
    }

    public CGameID GetRunningGameID()
    {
        if (!IsInitialized) return default;
        if (GetFriendGamePlayed(GetMySteamID(), out var gameInfo) && gameInfo.GameID.IsValid)
            return gameInfo.GameID;

        uint regApp = SteamLibraryScanner.GetRegistryRunningAppId(SteamDirectory);
        return regApp != 0 ? new CGameID(regApp) : default;
    }

    // --- Low-level VTable helpers ---
    private IntPtr CreateInterface(string version)
    {
        byte[] verBytes = Encoding.ASCII.GetBytes(version + '\0');
        fixed (byte* pVer = verBytes)
        {
            int retCode = 0;
            return _fnCreateInterface(pVer, &retCode);
        }
    }

    private static IntPtr GetVt(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    private static int CallVtInt(IntPtr obj, int slot) =>
        ((delegate* unmanaged[Cdecl]<IntPtr, int>)GetVt(obj, slot))(obj);

    private static int CallVtInt(IntPtr obj, int slot, int a0) =>
        ((delegate* unmanaged[Cdecl]<IntPtr, int, int>)GetVt(obj, slot))(obj, a0);

    private static byte CallVtByte(IntPtr obj, int slot) =>
        ((delegate* unmanaged[Cdecl]<IntPtr, byte>)GetVt(obj, slot))(obj);

    private static byte CallVtByteInt(IntPtr obj, int slot, int a0) =>
        ((delegate* unmanaged[Cdecl]<IntPtr, int, byte>)GetVt(obj, slot))(obj, a0);

    private static IntPtr GetClientSubInterface(IntPtr client, int slot, int user, int pipe, string version)
    {
        byte[] verBytes = Encoding.ASCII.GetBytes(version + '\0');
        fixed (byte* pVer = verBytes)
        {
            IntPtr fn = GetVt(client, slot);
            return ((delegate* unmanaged[Cdecl]<IntPtr, int, int, byte*, IntPtr>)fn)(client, user, pipe, pVer);
        }
    }

    private static IntPtr GetPipeSubInterface(IntPtr client, int slot, int pipe, string version)
    {
        byte[] verBytes = Encoding.ASCII.GetBytes(version + '\0');
        fixed (byte* pVer = verBytes)
        {
            IntPtr fn = GetVt(client, slot);
            return ((delegate* unmanaged[Cdecl]<IntPtr, int, byte*, IntPtr>)fn)(client, pipe, pVer);
        }
    }

    private static string PtrToUtf8(byte* ptr)
    {
        if (ptr == null) return string.Empty;
        int len = 0;
        while (len < 2048 && ptr[len] != 0) len++;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(ptr, len);
    }

    public void Dispose()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        if (_hPipe != 0 && SteamClient != IntPtr.Zero)
        {
            if (_hUser != 0)
            {
                ((delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)GetVt(SteamClient, 4))(SteamClient, _hPipe, _hUser);
                _hUser = 0;
            }
            if (CallVtByteInt(SteamClient, 1, _hPipe) != 0)
            {
                CallVtByte(SteamClient, 23); // BShutdownIfAllPipesClosed
            }
            _hPipe = 0;
        }
        IsInitialized = false;
    }
}
