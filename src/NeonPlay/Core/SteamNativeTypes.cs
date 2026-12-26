using System.Runtime.InteropServices;

namespace NeonPlay.Core;

public enum ESteamInitStatus
{
    Ok,
    SteamNotFound,
    SteamNotRunning,
    NotSignedIn,
    MethodsMissing
}

public enum EPersonaState
{
    Offline = 0,
    Online = 1,
    Busy = 2,
    Away = 3,
    Snooze = 4,
    LookingToTrade = 5,
    LookingToPlay = 6,
    Invisible = 7
}

public enum ESteamDeviceFormFactor
{
    Unknown = 0,
    Phone = 1,
    Tablet = 2,
    Computer = 3,
    TV = 4
}

public enum ERemoteClientLaunchResult
{
    OK = 1,
    Fail = 2,
    RequiresUI = 3,
    RequiresLaunchOption = 4,
    RequiresEULA = 5,
    Timeout = 6,
    StreamTimeout = 7,
    StreamClientFail = 8,
    OtherGameRunning = 9,
    DownloadStarted = 10,
    DownloadNoSpace = 11,
    DownloadFiltered = 12,
    DownloadRequiresUI = 13,
    AccessDenied = 14,
    NetworkError = 15,
    Progress = 16,
    ParentalUnlockFailed = 17,
    ScreenLocked = 18,
    Unsupported = 19,
    DisabledLocal = 20,
    DisabledRemote = 21,
    Broadcasting = 22,
    Busy = 23,
    DriversNotInstalled = 24,
    TransportUnavailable = 25,
    Canceled = 26,
    Invisible = 27,
    RestrictedCountry = 28
}

[StructLayout(LayoutKind.Sequential)]
public struct CallbackMsg_t
{
    public int HSteamUser;
    public int CallbackId;
    public IntPtr ParamPtr;
    public int ParamSize;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct CSteamID : IEquatable<CSteamID>
{
    public ulong Value;

    public CSteamID(ulong value) => Value = value;

    public static CSteamID GuestLinkInvitee =>
        // AccountID = 0, Instance = 1 (Desktop), AccountType = 1 (Individual), Universe = 1 (Public)
        new((1UL << 56) | (1UL << 52) | (1UL << 32) | 0UL);

    public uint AccountId => (uint)(Value & 0xFFFFFFFFUL);
    public uint AccountInstance => (uint)((Value >> 32) & 0xFFFFFUL);
    public uint AccountType => (uint)((Value >> 52) & 0xFUL);
    public uint Universe => (uint)((Value >> 56) & 0xFFUL);

    public bool IsValidIndividual =>
        Universe == 1 && AccountType == 1 && AccountId != 0 && AccountInstance <= 4;

    public bool Equals(CSteamID other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is CSteamID other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(CSteamID left, CSteamID right) => left.Value == right.Value;
    public static bool operator !=(CSteamID left, CSteamID right) => left.Value != right.Value;
    public override string ToString() => Value.ToString();
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct CGameID : IEquatable<CGameID>
{
    public ulong Value;

    public CGameID(ulong value) => Value = value;
    public CGameID(uint appId) => Value = appId & 0xFFFFFFUL;

    public static CGameID FromShortcutId(uint shortcutAppId) =>
        new(((ulong)shortcutAppId << 32) | 0x02000000UL);

    public uint AppId => (uint)(Value & 0xFFFFFFUL);
    public byte Type => (byte)((Value >> 24) & 0xFFUL);
    public uint ModId => (uint)((Value >> 32) & 0xFFFFFFFFUL);

    public bool IsSteamApp => Type == 0;
    public bool IsMod => Type == 1;
    public bool IsShortcut => Type == 2;

    public bool IsValid => Type switch
    {
        0 => AppId != 0,
        1 => AppId != 0 && (ModId & 0x80000000U) != 0,
        2 => (ModId & 0x80000000U) != 0,
        3 => AppId == 0 && (ModId & 0x80000000U) != 0,
        _ => false
    };

    public bool Equals(CGameID other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is CGameID other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(CGameID left, CGameID right) => left.Value == right.Value;
    public static bool operator !=(CGameID left, CGameID right) => left.Value != right.Value;
}

/// <summary>
/// Exact 36-byte packed RemotePlayPlayer_t expected by steamclient64.dll.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct RemotePlayPlayer_t
{
    public CSteamID PlayerID;         // 8 bytes (offset 0)
    public uint GuestID;              // 4 bytes (offset 8)
    public uint OverlayPIDGroupID;    // 4 bytes (offset 12)
    public ulong Unk2;                // 8 bytes (offset 16)
    public ulong Unk3;                // 8 bytes (offset 24)
    public uint Unk1;                 // 4 bytes (offset 32) -> Total 36 bytes
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct FriendGameInfo_t
{
    public CGameID GameID;            // 8 bytes (offset 0)
    public uint GameIP;               // 4 bytes (offset 8)
    public ushort GamePort;           // 2 bytes (offset 12)
    public ushort QueryPort;          // 2 bytes (offset 14)
    public CSteamID SteamIDLobby;     // 8 bytes (offset 16) -> Total 24 bytes
}

public static class SteamCallbackIds
{
    public const int PersonaStateChange = 304;
    public const int AvatarImageLoaded = 334;
    public const int AppInfoChanged = 1001;
    public const int RemotePlaySessionConnected = 5701;
    public const int RemotePlaySessionDisconnected = 5702;

    public const int ClientRemoteClientManagerBase = 1100000;
    public const int RemoteClientStartStreamSession = ClientRemoteClientManagerBase + 11;
    public const int RemoteClientStopStreamSession = ClientRemoteClientManagerBase + 12;
    public const int RemotePlayInviteResult = ClientRemoteClientManagerBase + 28;
    public const int RemotePlayClearControllers = ClientRemoteClientManagerBase + 35;
    public const int RemotePlayControllerIndexSet = ClientRemoteClientManagerBase + 36;
    public const int RemotePlayUpdateComplete = ClientRemoteClientManagerBase + 38;
}

public static class SteamResultMessages
{
    public static string Describe(ERemoteClientLaunchResult result, bool french) => result switch
    {
        ERemoteClientLaunchResult.Timeout or ERemoteClientLaunchResult.StreamTimeout =>
            french ? "Délai dépassé par Steam lors du démarrage du stream." : "Steam timed out while starting the session.",
        ERemoteClientLaunchResult.OtherGameRunning =>
            french ? "Un autre jeu est déjà en cours de partage." : "Another game is already being shared.",
        ERemoteClientLaunchResult.AccessDenied =>
            french ? "Steam a refusé la requête Remote Play." : "Steam refused the request.",
        ERemoteClientLaunchResult.NetworkError =>
            french ? "Erreur réseau lors de la création de la session." : "Network error while creating session.",
        ERemoteClientLaunchResult.ScreenLocked =>
            french ? "L'écran de ce PC est verrouillé." : "This PC's screen is locked.",
        ERemoteClientLaunchResult.Unsupported =>
            french ? "Steam indique que ce jeu ne peut pas être partagé directement." : "Steam says this game cannot be shared.",
        ERemoteClientLaunchResult.DisabledLocal =>
            french ? "Remote Play est désactivé dans vos paramètres Steam locaux." : "Remote Play is turned off in local Steam settings.",
        ERemoteClientLaunchResult.DisabledRemote =>
            french ? "Remote Play est désactivé chez votre ami." : "Remote Play is turned off on your friend's side.",
        ERemoteClientLaunchResult.Broadcasting =>
            french ? "Impossible de partager pendant une diffusion Steam Broadcast." : "Cannot share while Steam Broadcasting is active.",
        ERemoteClientLaunchResult.Busy =>
            french ? "Steam est déjà occupé par un autre flux." : "Steam is busy with another stream.",
        ERemoteClientLaunchResult.DriversNotInstalled =>
            french ? "Les pilotes de streaming Steam ne sont pas installés." : "Steam streaming drivers are not installed.",
        ERemoteClientLaunchResult.Canceled =>
            french ? "L'invitation a été annulée." : "The invite was canceled.",
        ERemoteClientLaunchResult.Invisible =>
            french ? "Steam bloque les invitations d'amis en mode Invisible ! Passez En ligne ou créez un Lien Invité." : "Steam blocks friend invites while Invisible. Go Online or use a Guest Link.",
        ERemoteClientLaunchResult.RestrictedCountry =>
            french ? "Remote Play Together n'est pas disponible dans la région de votre ami." : "Remote Play Together isn't available in your friend's country.",
        _ => french ? $"Steam n'a pas pu lancer la session (Code {(int)result})." : $"Steam couldn't start the session (Code {(int)result})."
    };

    public static string ControllerTypeName(int type, bool french) => type switch
    {
        1 or 2 or 3 or 10 => "Steam Controller",
        4 => "Steam Deck",
        31 => french ? "Manette Xbox 360" : "Xbox 360 Controller",
        32 => french ? "Manette Xbox One / Series" : "Xbox One / Series Controller",
        46 => "Xbox Elite",
        33 => "DualShock 3 (PS3)",
        34 or 47 => "DualShock 4 (PS4)",
        45 => "DualSense (PS5)",
        48 => "DualSense Edge",
        38 or 44 => "Switch Pro",
        39 => "Joy-Con (L)",
        40 => "Joy-Con (R)",
        41 => "Joy-Con Pair",
        42 => "Nintendo Switch",
        51 or 52 => "Nintendo Switch 2",
        43 => french ? "Contrôles Tactiles (Steam Link)" : "Touch Controls (Steam Link)",
        49 => "HORI Steam",
        50 => "8BitDo",
        _ => french ? "Manette Virtuelle" : "Gamepad"
    };
}
