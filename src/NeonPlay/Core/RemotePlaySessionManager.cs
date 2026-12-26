using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NeonPlay.Services;

namespace NeonPlay.Core;

public sealed class ConnectedGuestInfo
{
    public RemotePlayPlayer_t Player;
    public ulong Key { get; init; }
    public ulong SteamId { get; set; }
    public uint SessionId { get; set; }
    public int MissingChecks { get; set; }
    public bool KeyboardEnabled { get; set; } = true;
    public bool MouseEnabled { get; set; } = true;
    public bool ControllerEnabled { get; set; } = true;
    public DateTimeOffset JoinedAt { get; init; } = DateTimeOffset.Now;
    public string DeviceClientName { get; set; } = "";
    public ESteamDeviceFormFactor FormFactor { get; set; } = ESteamDeviceFormFactor.Unknown;
    public (int Width, int Height) Resolution { get; set; }

    public bool HasSavedBeforeMute { get; set; }
    public bool SavedKbd { get; set; }
    public bool SavedMouse { get; set; }
    public bool SavedCtrl { get; set; }
}

public sealed record WaitingInviteInfo(
    ulong FriendSteamId,
    uint GuestId,
    string Url,
    DateTimeOffset CreatedAt);

public sealed record ControllerSlotEntry(
    int SlotIndex,
    RemotePlayPlayer_t Player,
    int ControllerType);

public sealed unsafe class RemotePlaySessionManager
{
    private enum EGroupState { None, Waiting, Ready, Failed }
    private sealed record PendingInvite(CSteamID Invitee, uint AppId, bool AsChatLink);

    private readonly SteamClientBridge _bridge;
    private readonly AppSettingsService _settings;

    private bool _desktopStreamingEnabled;
    private uint _nextGuestId = 1;
    private uint _groupId = 1;
    private uint _gameOverlayPid;
    private ulong _gameOverlayPidForGame;
    private uint _groupAppId;
    private EGroupState _groupState = EGroupState.None;
    private bool _groupForNoGame;
    private bool _isShortcutGame;
    private int _groupWaitTicks;
    private ulong _activeSessionGameId;
    private int _gameGoneTicks;
    private DateTimeOffset? _sessionStartedAt;
    private long _lastGuestSyncMs;

    private readonly List<PendingInvite> _pendingInvites = new();
    private readonly List<RemotePlayPlayer_t> _sentInvites = new();
    private readonly List<ConnectedGuestInfo> _guests = new();
    private readonly Dictionary<uint, string> _guestLinkUrls = new();
    private readonly Dictionary<uint, DateTimeOffset> _guestLinkCreated = new();
    private readonly HashSet<uint> _consumedGuestSlots = new();
    private readonly Dictionary<ulong, string> _friendBackupUrls = new();
    private readonly Dictionary<uint, ulong> _chatLinkFriends = new();
    private readonly Dictionary<uint, RemotePlayPlayer_t> _streamPlayers = new();

    // Controller Order state
    private readonly Dictionary<uint, List<ControllerSlotEntry>> _buildingControllers = new();
    private readonly Dictionary<uint, List<ControllerSlotEntry>> _controllerLists = new();
    private uint _lastControllerGroup;
    private (bool Active, int SlotA, int SlotB, int IndexA, int IndexB, uint ExpectedCounter, long AtMs) _pendingSwap;

    // Temporary Screen Share & External Program Launcher state
    private uint _screenShareShortcutId;
    private bool _screenShareStopping;
    private bool _screenShareSeenRunning;
    private long _screenShareStartTick;
    private long _screenShareStopTick;
    private long _screenShareGoneTick;
    private ulong _screenShareRunCounter;
    private readonly List<EventWaitHandle> _screenShareStopEvents = new();

    private uint _tempProgramShortcutId;
    private ExternalProgramEntry? _activeTempProgram;
    private bool _tempProgramSeenRunning;
    private long _tempProgramStartTick;
    private long _tempProgramGoneTick;

    public uint ForcedNonSteamAppId { get; set; }
    public bool AllGuestsMuted { get; private set; }

    public IReadOnlyList<ConnectedGuestInfo> Guests => _guests;
    public uint CurrentGroupId => _groupId;
    public bool IsSharingDesktop => _desktopStreamingEnabled;
    public DateTimeOffset? SessionStartedAt => _sessionStartedAt;
    public bool IsScreenShareActive => _screenShareShortcutId != 0 && !_screenShareStopping && IsOurScreenShare(_bridge.GetRunningGameID());
    public bool IsScreenShareStarting => _screenShareShortcutId != 0 && !_screenShareStopping && !_screenShareSeenRunning && !IsScreenShareActive && (Environment.TickCount64 - _screenShareStartTick < 30000);
    public ExternalProgramEntry? ActiveTempProgram => _tempProgramShortcutId != 0 ? _activeTempProgram : null;
    public bool IsTempProgramStarting => _tempProgramShortcutId != 0 && !_tempProgramSeenRunning && !IsOurTempProgram(_bridge.GetRunningGameID()) && (Environment.TickCount64 - _tempProgramStartTick < 45000);

    public bool IsSessionActive =>
        _guests.Count > 0 ||
        _sentInvites.Count > 0 ||
        _pendingInvites.Count > 0 ||
        _desktopStreamingEnabled ||
        _groupState == EGroupState.Waiting;

    public event Action? OnStateChanged;
    public event Action<string, string, bool>? OnBannerNotification; // (title, detail, isError)
    public event Action<ConnectedGuestInfo, bool>? OnGuestConnectionEvent; // (guest, joined)
    public event Action<string, uint>? OnGuestLinkReady; // (url, guestSlot)

    public RemotePlaySessionManager(SteamClientBridge bridge, AppSettingsService settings)
    {
        _bridge = bridge;
        _settings = settings;
        _bridge.OnSteamCallback += HandleSteamCallback;
    }

    public bool IsOurScreenShare(CGameID gid) =>
        _screenShareShortcutId != 0 && gid.IsValid && gid.IsShortcut && gid.ModId == _screenShareShortcutId;

    public bool IsOurTempProgram(CGameID gid) =>
        _tempProgramShortcutId != 0 && gid.IsValid && gid.IsShortcut && gid.ModId == _tempProgramShortcutId;

    public static string NormalizeClickableUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        return trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;
    }

    public static ulong ComputeGuestKey(RemotePlayPlayer_t p) =>
        p.PlayerID.AccountId != 0 ? p.PlayerID.Value : (0xFFFFFFFF00000000UL | p.GuestID);

    // --- Tick (called every 200ms on UI Dispatcher) ---
    public void Tick()
    {
        if (!_bridge.IsInitialized) return;

        _bridge.RunCallbacks();
        TickScreenShare();
        TickTempProgram();
        TickGroupCreation();
        TickActiveSession();
    }

    // --- Invitations & Group Lifecycle ---
    public void SendFriendInvite(CSteamID friendId) => EnqueueInvite(friendId);
    public void CreateGuestInviteLink() => EnqueueInvite(CSteamID.GuestLinkInvitee);

    private void EnqueueInvite(CSteamID invitee)
    {
        CGameID gameId = _bridge.GetRunningGameID();
        if (!gameId.IsValid)
        {
            Notify(
                _settings.IsFrench ? "Aucun jeu en cours" : "No game running",
                _settings.IsFrench ? "Lancez d'abord un jeu via Steam, un .exe externe ou activez le Partage d'Écran." : "Start a game through Steam, launch an external .exe, or start Screen Share first.",
                isError: true);
            return;
        }

        bool isSteamApp = gameId.IsSteamApp && gameId.AppId != ForcedNonSteamAppId;
        bool isScreenShare = IsOurScreenShare(gameId);
        bool desktopShare = !isSteamApp;
        uint targetAppId = desktopShare ? ForcedNonSteamAppId : gameId.AppId;

        if (_activeSessionGameId != 0 && _activeSessionGameId != gameId.Value)
        {
            EndSession(silent: true);
        }

        _activeSessionGameId = gameId.Value;
        _gameGoneTicks = 0;
        _sessionStartedAt ??= DateTimeOffset.Now;
        _isShortcutGame = gameId.IsShortcut && !isScreenShare;

        var rcm = _bridge.RemoteManager;
        if (desktopShare && (!_desktopStreamingEnabled || !rcm.BStreamingDesktopToRemotePlayTogetherEnabled()))
        {
            rcm.SetStreamingDesktopToRemotePlayTogetherEnabled(true);
            _desktopStreamingEnabled = true;
        }

        if (_gameOverlayPidForGame != gameId.Value || (_gameOverlayPid != 0 && !Win32Interop.IsProcessRunning(_gameOverlayPid)))
        {
            _gameOverlayPid = Win32Interop.FindGameOverlayPid();
            _gameOverlayPidForGame = gameId.Value;
        }

        if (_groupState is EGroupState.Ready or EGroupState.Failed)
        {
            uint live = ResolveLiveGroup(rcm);
            if (live != 0 && targetAppId == _groupAppId)
            {
                _groupId = live;
                _groupState = EGroupState.Ready;
            }
            else
            {
                _groupState = EGroupState.None;
            }
        }

        uint queuedApp = _groupState == EGroupState.Waiting ? _groupAppId : targetAppId;
        bool sendAsChatLink = desktopShare && invitee.AccountId != 0;
        _pendingInvites.Add(new PendingInvite(invitee, queuedApp, sendAsChatLink));

        if (_groupState == EGroupState.None)
        {
            _groupAppId = targetAppId;
            _groupForNoGame = false;

            uint leftover = ResolveLiveGroup(rcm);
            uint leftoverZero = targetAppId != 0 ? rcm.GetLocalRemotePlayTogetherGroupID(0) : 0;
            if (leftoverZero == leftover) leftoverZero = 0;

            bool inUse = _guests.Count > 0 || _sentInvites.Count > 0 || rcm.BIsStreamingSessionActive();
            if (leftover != 0 && inUse)
            {
                _groupId = leftover;
                _groupState = EGroupState.Ready;
                SteamVTableScanner.Log($"[Session] Réutilisation du groupe Remote Play actif #{leftover}");
            }
            else
            {
                if (!inUse)
                {
                    if (leftover != 0) rcm.DisbandRemotePlayTogetherGroup(leftover);
                    if (leftoverZero != 0) rcm.DisbandRemotePlayTogetherGroup(leftoverZero);
                }
                bool ok = rcm.BCreateRemotePlayGroup(targetAppId);
                SteamVTableScanner.Log($"[Session] Création du groupe Remote Play (App={targetAppId}) -> {ok}");
                _groupState = EGroupState.Waiting;
                _groupWaitTicks = 0;
            }
        }

        OnStateChanged?.Invoke();
    }

    private uint ResolveLiveGroup(RemoteClientManagerProxy rcm)
    {
        if (_isShortcutGame && _gameOverlayPid != 0)
        {
            uint byPid = rcm.GetRemotePlayTogetherGroupIDForOverlayPID(_gameOverlayPid);
            if (byPid != 0) return byPid;
        }
        uint g = rcm.GetLocalRemotePlayTogetherGroupID(_groupAppId);
        if (g == 0 && _gameOverlayPid != 0 && !_isShortcutGame)
            g = rcm.GetRemotePlayTogetherGroupIDForOverlayPID(_gameOverlayPid);
        if (g == 0 && _groupForNoGame)
            g = rcm.GetLocalRemotePlayTogetherGroupID(0);
        return g;
    }

    private void TickGroupCreation()
    {
        var rcm = _bridge.RemoteManager;

        if (_groupState == EGroupState.Waiting)
        {
            uint g = ResolveLiveGroup(rcm);
            if (g != 0)
            {
                _groupId = g;
                _groupState = EGroupState.Ready;
                SteamVTableScanner.Log($"[Session] Groupe #{g} prêt après {_groupWaitTicks} ticks (OverlayPID={_gameOverlayPid}).");
            }
            else
            {
                _groupWaitTicks++;
                if (_groupWaitTicks is 5 or 12)
                    rcm.BCreateRemotePlayGroup(_groupAppId);
                if (_groupAppId != 0 && _groupWaitTicks is 15 or 25)
                    rcm.BCreateRemotePlayGroup(0);

                if (_groupWaitTicks >= 45)
                {
                    uint fallback = _groupAppId != 0 ? rcm.GetLocalRemotePlayTogetherGroupID(0) : 0;
                    _groupForNoGame = fallback != 0;
                    _groupId = fallback != 0 ? fallback : 1;
                    _groupState = EGroupState.Ready;
                    SteamVTableScanner.Log($"[Session] Fallback groupe #{_groupId} après attente.");
                }
            }
        }

        if (_groupState == EGroupState.Ready && _pendingInvites.Count > 0)
        {
            bool anyRefused = false;
            foreach (var pi in _pendingInvites)
            {
                bool isFriend = pi.Invitee.AccountId != 0;
                bool asLink = isFriend && pi.AsChatLink;
                uint guestSlot = 0;

                if (!isFriend || asLink)
                {
                    guestSlot = rcm.GetAvailableRemotePlayTogetherGuestID(_groupId);
                    if (guestSlot == 0) guestSlot = _nextGuestId;
                    _nextGuestId = guestSlot + 1;
                }

                CSteamID actualInvitee = asLink ? CSteamID.GuestLinkInvitee : pi.Invitee;
                var rpp = new RemotePlayPlayer_t
                {
                    PlayerID = actualInvitee,
                    GuestID = guestSlot,
                    OverlayPIDGroupID = _groupId
                };

                bool sent = rcm.BCreateRemotePlayInviteAndSession(rpp, pi.AppId);
                SteamVTableScanner.Log($"[Invite] Envoi BCreateRemotePlayInviteAndSession(guest={guestSlot}, group={_groupId}, app={pi.AppId}) -> {sent}");

                if (sent)
                {
                    if (guestSlot != 0)
                    {
                        _sentInvites.RemoveAll(x => x.PlayerID.AccountId == 0 && x.GuestID == guestSlot);
                        _consumedGuestSlots.Remove(guestSlot);
                        _guestLinkUrls.Remove(guestSlot);
                        _chatLinkFriends.Remove(guestSlot);
                        _guestLinkCreated[guestSlot] = DateTimeOffset.Now;
                    }
                    if (asLink)
                    {
                        _chatLinkFriends[guestSlot] = pi.Invitee.Value;
                    }
                    _sentInvites.Add(rpp);
                }
                else
                {
                    anyRefused = true;
                }
            }
            _pendingInvites.Clear();

            if (anyRefused)
            {
                if (_guests.Count == 0 && _sentInvites.Count == 0)
                    EndSession(silent: true);

                Notify(
                    _settings.IsFrench ? "Invitation refusée par Steam" : "Invite refused by Steam",
                    _settings.IsFrench ? "Réessayez ou relancez le jeu via Steam." : "Try again or restart the game through Steam.",
                    isError: true);
            }
            OnStateChanged?.Invoke();
        }
    }

    private void TickActiveSession()
    {
        if (_activeSessionGameId == 0 || !IsSessionActive) return;

        SyncConnectedGuests(forceNow: false);

        CGameID running = _bridge.GetRunningGameID();
        if (running.IsValid && running.Value == _activeSessionGameId)
        {
            _gameGoneTicks = 0;
            return;
        }

        if (++_gameGoneTicks >= 15) // ~3 seconds grace period
        {
            bool wasDesktop = _desktopStreamingEnabled;
            EndSession(silent: true);
            Notify(
                _settings.IsFrench ? "Session terminée automatiquement" : "Session ended automatically",
                wasDesktop
                    ? (_settings.IsFrench ? "Le jeu s'est fermé : partage d'écran coupé par sécurité." : "The game closed, so screen sharing stopped.")
                    : (_settings.IsFrench ? "Le jeu s'est fermé." : "The game closed."),
                isError: false);
        }
    }

    public List<WaitingInviteInfo> GetWaitingInvites()
    {
        var list = new List<WaitingInviteInfo>();
        foreach (var sent in _sentInvites)
        {
            bool isLink = sent.PlayerID.AccountId == 0;
            ulong friendId = isLink
                ? _chatLinkFriends.GetValueOrDefault(sent.GuestID, 0UL)
                : sent.PlayerID.Value;

            bool used = isLink && _consumedGuestSlots.Contains(sent.GuestID);
            if (!used)
            {
                foreach (var g in _guests)
                {
                    if ((sent.GuestID != 0 && g.Player.GuestID == sent.GuestID) ||
                        (friendId != 0 && g.SteamId == friendId))
                    {
                        used = true;
                        break;
                    }
                }
            }

            if (!used)
            {
                string url = isLink
                    ? _guestLinkUrls.GetValueOrDefault(sent.GuestID, "")
                    : _friendBackupUrls.GetValueOrDefault(friendId, "");
                var created = _guestLinkCreated.GetValueOrDefault(sent.GuestID, DateTimeOffset.Now);
                list.Add(new WaitingInviteInfo(friendId, sent.GuestID, url, created));
            }
        }
        return list;
    }

    public string GetLatestActiveGuestLink()
    {
        var waiting = GetWaitingInvites();
        for (int i = waiting.Count - 1; i >= 0; i--)
        {
            if (waiting[i].FriendSteamId == 0 && !string.IsNullOrEmpty(waiting[i].Url))
                return waiting[i].Url;
        }
        return string.Empty;
    }

    public void CancelWaitingInvite(ulong friendSteamId, uint guestId)
    {
        for (int i = 0; i < _sentInvites.Count; i++)
        {
            var sent = _sentInvites[i];
            bool isLink = sent.PlayerID.AccountId == 0;
            ulong who = isLink ? _chatLinkFriends.GetValueOrDefault(sent.GuestID, 0UL) : sent.PlayerID.Value;
            if (who != friendSteamId || sent.GuestID != guestId) continue;

            _bridge.RemoteManager.CancelRemotePlayInviteAndSession(sent);
            _sentInvites.RemoveAt(i);
            _guestLinkUrls.Remove(sent.GuestID);
            _consumedGuestSlots.Remove(sent.GuestID);
            if (isLink) _chatLinkFriends.Remove(sent.GuestID);
            if (who != 0) _friendBackupUrls.Remove(who);

            if (_guests.Count == 0 && _sentInvites.Count == 0 && _pendingInvites.Count == 0)
                EndSession(silent: true);

            OnStateChanged?.Invoke();
            return;
        }
    }

    public void EndSession(bool silent = false)
    {
        var rcm = _bridge.RemoteManager;
        foreach (var g in _guests)
        {
            if (g.SessionId != 0) rcm.StopStreamingSession(g.SessionId);
            rcm.CancelRemotePlayInviteAndSession(g.Player);
        }
        foreach (var sent in _sentInvites)
        {
            rcm.CancelRemotePlayInviteAndSession(sent);
        }
        if (_desktopStreamingEnabled || rcm.BStreamingDesktopToRemotePlayTogetherEnabled())
        {
            rcm.SetStreamingDesktopToRemotePlayTogetherEnabled(false);
        }

        ResetSessionState();
        if (!silent)
        {
            Notify(
                _settings.IsFrench ? "Session arrêtée" : "Session ended",
                _settings.IsFrench ? "Tous les invités et liens actifs ont été déconnectés." : "All guests and active invite links were disconnected.",
                isError: false);
        }
        OnStateChanged?.Invoke();
    }

    private void ResetSessionState()
    {
        _desktopStreamingEnabled = false;
        _activeSessionGameId = 0;
        _gameGoneTicks = 0;
        _sessionStartedAt = null;
        _nextGuestId = 1;
        _groupState = EGroupState.None;
        _groupForNoGame = false;
        _isShortcutGame = false;
        AllGuestsMuted = false;
        _pendingInvites.Clear();
        _sentInvites.Clear();
        _guests.Clear();
        _guestLinkUrls.Clear();
        _guestLinkCreated.Clear();
        _consumedGuestSlots.Clear();
        _friendBackupUrls.Clear();
        _chatLinkFriends.Clear();
        _streamPlayers.Clear();
        _lastGuestSyncMs = 0;
    }

    // --- Guest Input Control & Quick Profiles ---
    public void SetGuestPermissions(ulong key, bool kbd, bool mouse, bool ctrl)
    {
        var g = _guests.FirstOrDefault(x => x.Key == key);
        if (g == null) return;
        g.KeyboardEnabled = kbd;
        g.MouseEnabled = mouse;
        g.ControllerEnabled = ctrl;
        g.HasSavedBeforeMute = false;
        AllGuestsMuted = false;

        ApplyGuestPermissions(g);
        if (g.SteamId != 0)
            _settings.SaveFriendPermissions(g.SteamId, kbd, mouse, ctrl);

        OnStateChanged?.Invoke();
    }

    public void SetAllGuestsPeripheral(int peripheralIndex, bool enabled)
    {
        foreach (var g in _guests)
        {
            if (peripheralIndex == 0) g.KeyboardEnabled = enabled;
            else if (peripheralIndex == 1) g.MouseEnabled = enabled;
            else g.ControllerEnabled = enabled;

            g.HasSavedBeforeMute = false;
            ApplyGuestPermissions(g);
        }
        AllGuestsMuted = false;
        OnStateChanged?.Invoke();
    }

    public void TakeAllControl()
    {
        foreach (var g in _guests)
        {
            if (!g.HasSavedBeforeMute)
            {
                g.SavedKbd = g.KeyboardEnabled;
                g.SavedMouse = g.MouseEnabled;
                g.SavedCtrl = g.ControllerEnabled;
                g.HasSavedBeforeMute = true;
            }
            g.KeyboardEnabled = false;
            g.MouseEnabled = false;
            g.ControllerEnabled = false;
            ApplyGuestPermissions(g);
        }
        AllGuestsMuted = true;
        OnStateChanged?.Invoke();
    }

    public void GiveBackControl()
    {
        foreach (var g in _guests)
        {
            if (g.HasSavedBeforeMute)
            {
                g.KeyboardEnabled = g.SavedKbd;
                g.MouseEnabled = g.SavedMouse;
                g.ControllerEnabled = g.SavedCtrl;
                g.HasSavedBeforeMute = false;
            }
            else
            {
                g.KeyboardEnabled = g.MouseEnabled = g.ControllerEnabled = true;
            }
            ApplyGuestPermissions(g);
        }
        AllGuestsMuted = false;
        OnStateChanged?.Invoke();
    }

    public void KickGuest(ulong key)
    {
        var g = _guests.FirstOrDefault(x => x.Key == key);
        if (g == null) return;

        var rcm = _bridge.RemoteManager;
        _guests.Remove(g);
        _streamPlayers.Remove(g.SessionId);

        if (g.SessionId != 0) rcm.StopStreamingSession(g.SessionId);
        rcm.CancelRemotePlayInviteAndSession(g.Player);

        for (int i = _sentInvites.Count - 1; i >= 0; i--)
        {
            var sent = _sentInvites[i];
            bool theirLink = sent.PlayerID.AccountId == 0 && sent.GuestID == g.Player.GuestID;
            if ((g.SteamId != 0 && sent.PlayerID.Value == g.SteamId) || theirLink)
            {
                rcm.CancelRemotePlayInviteAndSession(sent);
                _guestLinkUrls.Remove(sent.GuestID);
                _consumedGuestSlots.Remove(sent.GuestID);
                if (theirLink) _chatLinkFriends.Remove(sent.GuestID);
                if (g.SteamId != 0) _friendBackupUrls.Remove(g.SteamId);
                _sentInvites.RemoveAt(i);
            }
        }
        OnStateChanged?.Invoke();
    }

    private void ApplyGuestPermissions(ConnectedGuestInfo g)
    {
        var rcm = _bridge.RemoteManager;
        rcm.SetPerUserKeyboardInputEnabled(g.Player, g.KeyboardEnabled);
        rcm.SetPerUserMouseInputEnabled(g.Player, g.MouseEnabled);
        rcm.SetPerUserControllerInputEnabled(g.Player, g.ControllerEnabled);
        SteamVTableScanner.Log($"[Contrôles] Invité #{g.Player.GuestID} ({g.SteamId}) -> Clavier={g.KeyboardEnabled}, Souris={g.MouseEnabled}, Manette={g.ControllerEnabled}");
    }

    // --- Controller Order & Rumble ---
    public IReadOnlyList<ControllerSlotEntry> GetControllerSlots()
    {
        uint grp = _controllerLists.ContainsKey(_groupId) ? _groupId : _lastControllerGroup;
        return grp != 0 && _controllerLists.TryGetValue(grp, out var list) ? list : Array.Empty<ControllerSlotEntry>();
    }

    public bool IsControllerSlotInUse(int slot) =>
        slot is >= 0 and < 20 && _bridge.Controllers.GetControllerIndexForGamepadIndex(slot) >= 0;

    public bool SwapControllerSlots(int slotA, int slotB)
    {
        var ctrl = _bridge.Controllers;
        if (!ctrl.CanMove || slotA == slotB || slotA < 0 || slotB < 0 || slotA >= 20 || slotB >= 20)
            return false;

        int idxA = ctrl.GetControllerIndexForGamepadIndex(slotA);
        int idxB = ctrl.GetControllerIndexForGamepadIndex(slotB);
        uint counter = ctrl.GetGamepadIndexChangeCounter();
        bool swapped = ctrl.BSwapGamepadIndex(counter, slotA, slotB);
        _bridge.RemoteManager.OnRemotePlayUIMovedController();

        if (swapped)
        {
            _pendingSwap = (true, slotA, slotB, idxA, idxB, counter + 1, Environment.TickCount64);
            CheckControllerSwapRevert();

            foreach (var list in _controllerLists.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    int s = list[i].SlotIndex;
                    int next = s == slotA ? slotB : (s == slotB ? slotA : s);
                    if (next != s) list[i] = list[i] with { SlotIndex = next };
                }
                list.Sort((a, b) => a.SlotIndex.CompareTo(b.SlotIndex));
            }
            OnStateChanged?.Invoke();
        }
        return swapped;
    }

    public void RumbleControllerSlot(int slot)
    {
        int idx = _bridge.Controllers.GetControllerIndexForGamepadIndex(slot);
        if (idx >= 0) _bridge.Controllers.IdentifyControllerRumbleEffect(idx);
    }

    private void CheckControllerSwapRevert()
    {
        if (!_pendingSwap.Active) return;
        if (Environment.TickCount64 - _pendingSwap.AtMs > 3000)
        {
            _pendingSwap.Active = false;
            return;
        }
        var ctrl = _bridge.Controllers;
        if (ctrl.GetGamepadIndexChangeCounter() == _pendingSwap.ExpectedCounter)
            return;

        var ps = _pendingSwap;
        _pendingSwap.Active = false;
        if (ps.IndexA != ps.IndexB &&
            ctrl.GetControllerIndexForGamepadIndex(ps.SlotA) == ps.IndexA &&
            ctrl.GetControllerIndexForGamepadIndex(ps.SlotB) == ps.IndexB)
        {
            uint c = ctrl.GetGamepadIndexChangeCounter();
            ctrl.BSwapGamepadIndex(c, ps.SlotA, ps.SlotB);
            _bridge.RemoteManager.OnRemotePlayUIMovedController();
            SteamVTableScanner.Log($"[Manettes] Steam avait annulé le 1er échange ({ps.SlotA}<->{ps.SlotB}), ré-appliqué automatiquement !");
        }
    }

    // --- Screen Share (Temporary Stand-In Shortcut) ---
    public bool StartScreenShare(out string errorMessage)
    {
        errorMessage = string.Empty;
        if (_screenShareShortcutId != 0 && !_screenShareStopping && (IsScreenShareActive || IsScreenShareStarting))
            return true;

        if (_screenShareShortcutId != 0)
            FinishScreenShareNow();

        var sc = _bridge.Shortcuts;
        if (!sc.CanAddTemporary)
        {
            errorMessage = _settings.IsFrench
                ? "Cette version de Steam n'expose pas les raccourcis temporaires."
                : "This Steam version doesn't expose temporary shortcuts.";
            return false;
        }

        int myPid = Environment.ProcessId;
        ulong runIndex = ++_screenShareRunCounter;
        string evtName = $@"Local\NeonPlay-ScreenShare-{myPid}-{runIndex}";
        var stopEvt = new EventWaitHandle(false, EventResetMode.ManualReset, evtName);
        _screenShareStopEvents.Add(stopEvt);

        string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        string folder = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        string title = _settings.IsFrench ? "Partage d'écran (Neon Play)" : "Screen Share (Neon Play)";

        uint appId = sc.AddTemporaryShortcut(title, exePath, "");
        if (appId == 0)
        {
            errorMessage = _settings.IsFrench ? "Steam n'a pas pu créer le relais de partage d'écran." : "Steam couldn't add the screen share shortcut.";
            return false;
        }

        sc.SetShortcutStartDir(appId, folder);
        sc.SetShortcutCommandLine(appId, $"--share-screen {myPid}-{runIndex}");

        ulong gameId64 = CGameID.FromShortcutId(appId).Value;
        try
        {
            Process.Start(new ProcessStartInfo($"steam://rungameid/{gameId64}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            sc.RemoveShortcut(appId);
            errorMessage = ex.Message;
            return false;
        }

        _screenShareShortcutId = appId;
        _screenShareStopping = false;
        _screenShareSeenRunning = false;
        _screenShareGoneTick = 0;
        _screenShareStartTick = Environment.TickCount64;
        SteamVTableScanner.Log($"[ScreenShare] Relais temporaire #{appId} démarré via steam://rungameid/{gameId64}");
        OnStateChanged?.Invoke();
        return true;
    }

    public void StopScreenShare(bool appClosing = false)
    {
        if (_screenShareShortcutId == 0) return;
        if (IsSessionActive) EndSession(silent: true);

        if (appClosing)
        {
            FinishScreenShareNow();
            return;
        }

        if (_screenShareStopEvents.Count > 0)
            _screenShareStopEvents[^1].Set();

        _screenShareStopping = true;
        _screenShareStopTick = Environment.TickCount64;
        OnStateChanged?.Invoke();
    }

    private void FinishScreenShareNow()
    {
        if (_screenShareStopEvents.Count > 0)
            _screenShareStopEvents[^1].Set();
        if (_screenShareShortcutId != 0)
            _bridge.Shortcuts.RemoveShortcut(_screenShareShortcutId);

        _screenShareShortcutId = 0;
        _screenShareStopping = false;
        _screenShareSeenRunning = false;
        _screenShareGoneTick = 0;
    }

    private void TickScreenShare()
    {
        if (_screenShareShortcutId == 0) return;
        long now = Environment.TickCount64;
        bool running = IsOurScreenShare(_bridge.GetRunningGameID());

        if (_screenShareStopping)
        {
            if (!running || now - _screenShareStopTick > 15000)
            {
                FinishScreenShareNow();
                OnStateChanged?.Invoke();
            }
            return;
        }
        if (running)
        {
            if (!_screenShareSeenRunning)
            {
                _screenShareSeenRunning = true;
                OnStateChanged?.Invoke();
            }
            _screenShareGoneTick = 0;
            return;
        }
        if (_screenShareSeenRunning)
        {
            if (_screenShareGoneTick == 0) _screenShareGoneTick = now;
            if (now - _screenShareGoneTick >= 3000)
            {
                FinishScreenShareNow();
                OnStateChanged?.Invoke();
            }
            return;
        }
        if (now - _screenShareStartTick >= 30000)
        {
            FinishScreenShareNow();
            Notify(
                _settings.IsFrench ? "Échec du partage d'écran" : "Screen share failed",
                _settings.IsFrench ? "Steam n'a pas démarré le relais à temps." : "Steam didn't start the screen share stand-in.",
                isError: true);
            OnStateChanged?.Invoke();
        }
    }

    // --- Launch Any External .EXE Through Steam (With Audio + Window Isolation!) ---
    public bool LaunchExternalProgram(ExternalProgramEntry prog, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!File.Exists(prog.ExePath))
        {
            errorMessage = _settings.IsFrench ? $"Fichier introuvable : {prog.ExePath}" : $"File not found: {prog.ExePath}";
            return false;
        }

        if (_tempProgramShortcutId != 0)
        {
            if (IsOurTempProgram(_bridge.GetRunningGameID()) || IsTempProgramStarting)
            {
                errorMessage = _settings.IsFrench ? "Un programme externe est déjà en lancement." : "A program is already starting.";
                return false;
            }
            _bridge.Shortcuts.RemoveShortcut(_tempProgramShortcutId);
            _tempProgramShortcutId = 0;
        }

        var sc = _bridge.Shortcuts;
        if (!sc.CanAddTemporary)
        {
            errorMessage = _settings.IsFrench ? "Raccourcis temporaires indisponibles dans ce client Steam." : "Temporary shortcuts unavailable.";
            return false;
        }

        string title = string.IsNullOrWhiteSpace(prog.Name) ? Path.GetFileNameWithoutExtension(prog.ExePath) : prog.Name;
        string folder = Path.GetDirectoryName(prog.ExePath) ?? "";

        uint appId = sc.AddTemporaryShortcut(title, prog.ExePath, "");
        if (appId == 0)
        {
            errorMessage = _settings.IsFrench ? $"Steam n'a pas pu ajouter {title}." : $"Steam couldn't add {title}.";
            return false;
        }

        if (!string.IsNullOrEmpty(folder)) sc.SetShortcutStartDir(appId, folder);
        if (!string.IsNullOrWhiteSpace(prog.LaunchArguments)) sc.SetShortcutCommandLine(appId, prog.LaunchArguments);

        ulong gameId64 = CGameID.FromShortcutId(appId).Value;
        try
        {
            Process.Start(new ProcessStartInfo($"steam://rungameid/{gameId64}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            sc.RemoveShortcut(appId);
            errorMessage = ex.Message;
            return false;
        }

        _tempProgramShortcutId = appId;
        _activeTempProgram = prog with { Name = title, LastLaunchedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        _tempProgramSeenRunning = false;
        _tempProgramGoneTick = 0;
        _tempProgramStartTick = Environment.TickCount64;
        _settings.RememberExternalProgram(_activeTempProgram);

        SteamVTableScanner.Log($"[Launcher] Programme hors-Steam '{title}' lancé via Steam (Shortcut #{appId}).");
        OnStateChanged?.Invoke();
        return true;
    }

    private void TickTempProgram()
    {
        if (_tempProgramShortcutId == 0) return;
        long now = Environment.TickCount64;
        if (IsOurTempProgram(_bridge.GetRunningGameID()))
        {
            if (!_tempProgramSeenRunning)
            {
                _tempProgramSeenRunning = true;
                OnStateChanged?.Invoke();
            }
            _tempProgramGoneTick = 0;
            return;
        }
        if (_tempProgramSeenRunning)
        {
            if (_tempProgramGoneTick == 0) _tempProgramGoneTick = now;
            if (now - _tempProgramGoneTick >= 3000)
            {
                _bridge.Shortcuts.RemoveShortcut(_tempProgramShortcutId);
                _tempProgramShortcutId = 0;
                _activeTempProgram = null;
                OnStateChanged?.Invoke();
            }
            return;
        }
        if (now - _tempProgramStartTick >= 45000)
        {
            _bridge.Shortcuts.RemoveShortcut(_tempProgramShortcutId);
            _tempProgramShortcutId = 0;
            _activeTempProgram = null;
            OnStateChanged?.Invoke();
        }
    }

    // --- Steam Callback Handling ---
    private void HandleSteamCallback(int callbackId, IntPtr paramPtr, int paramSize)
    {
        if (paramPtr == IntPtr.Zero) return;

        switch (callbackId)
        {
            case SteamCallbackIds.RemoteClientStartStreamSession:
                if (paramSize >= 48)
                {
                    uint sessionId = *(uint*)paramPtr;
                    var player = *(RemotePlayPlayer_t*)(paramPtr + 4);
                    OnRemoteStreamStart(sessionId, player);
                }
                break;

            case SteamCallbackIds.RemoteClientStopStreamSession:
                if (paramSize >= 40)
                {
                    uint sessionId = *(uint*)paramPtr;
                    var player = *(RemotePlayPlayer_t*)(paramPtr + 4);
                    OnRemoteStreamStop(sessionId, player);
                }
                break;

            case SteamCallbackIds.RemotePlayInviteResult:
                if (paramSize >= 64)
                {
                    var player = *(RemotePlayPlayer_t*)paramPtr;
                    var result = (ERemoteClientLaunchResult)(*(int*)(paramPtr + 36));
                    byte* pUrl = (byte*)(paramPtr + 48);
                    int maxLen = Math.Min(1024, paramSize - 48);
                    int len = 0;
                    while (len < maxLen && pUrl[len] != 0) len++;
                    string url = len > 0 ? Encoding.UTF8.GetString(pUrl, len) : "";
                    OnInviteResult(player, result, url);
                }
                break;

            case SteamCallbackIds.RemotePlaySessionConnected:
                SyncConnectedGuests(forceNow: true);
                break;

            case SteamCallbackIds.RemotePlaySessionDisconnected:
                if (paramSize >= 4)
                {
                    uint sessionId = *(uint*)paramPtr;
                    HandleGuestLeft(sessionId, null);
                }
                break;

            case SteamCallbackIds.RemotePlayClearControllers:
                if (paramSize >= 4)
                {
                    uint grp = *(uint*)paramPtr;
                    _buildingControllers[grp] = new List<ControllerSlotEntry>();
                }
                break;

            case SteamCallbackIds.RemotePlayControllerIndexSet:
                if (paramSize >= 48)
                {
                    uint grp = *(uint*)paramPtr;
                    uint slot = *(uint*)(paramPtr + 4);
                    var player = *(RemotePlayPlayer_t*)(paramPtr + 8);
                    int type = *(int*)(paramPtr + 44);
                    if (slot < 20)
                    {
                        if (!_buildingControllers.TryGetValue(grp, out var list))
                        {
                            list = new List<ControllerSlotEntry>();
                            _buildingControllers[grp] = list;
                        }
                        var entry = new ControllerSlotEntry((int)slot, player, type);
                        int existing = list.FindIndex(x => x.SlotIndex == (int)slot);
                        if (existing >= 0) list[existing] = entry;
                        else list.Add(entry);
                    }
                }
                break;

            case SteamCallbackIds.RemotePlayUpdateComplete:
                if (paramSize >= 4)
                {
                    uint grp = *(uint*)paramPtr;
                    if (_buildingControllers.TryGetValue(grp, out var built))
                    {
                        var sorted = built.OrderBy(x => x.SlotIndex).ToList();
                        _controllerLists[grp] = sorted;
                        _lastControllerGroup = grp;
                        CheckControllerSwapRevert();
                        OnStateChanged?.Invoke();
                    }
                }
                break;

            case SteamCallbackIds.AvatarImageLoaded:
                if (paramSize >= 8)
                {
                    ulong sid = *(ulong*)paramPtr;
                    _bridge.InvalidateAvatar(sid);
                    OnStateChanged?.Invoke();
                }
                break;

            case SteamCallbackIds.PersonaStateChange:
            case SteamCallbackIds.AppInfoChanged:
                OnStateChanged?.Invoke();
                break;
        }
    }

    private void OnRemoteStreamStart(uint sessionId, RemotePlayPlayer_t player)
    {
        if (player.PlayerID.AccountId != 0 && player.PlayerID == _bridge.GetMySteamID())
            return;
        if (player.PlayerID.Value == 0)
            return;

        _streamPlayers[sessionId] = player;
        if (_bridge.SteamRemotePlay == IntPtr.Zero)
        {
            if (player.PlayerID.AccountId != 0)
                RegisterConnectedGuest(player, sessionId);
            return;
        }
        SyncConnectedGuests(forceNow: true);
    }

    private void OnRemoteStreamStop(uint sessionId, RemotePlayPlayer_t player)
    {
        if (player.PlayerID == _bridge.GetMySteamID())
        {
            _bridge.RemoteManager.SetStreamingDesktopToRemotePlayTogetherEnabled(false);
            ResetSessionState();
            OnStateChanged?.Invoke();
            return;
        }
        HandleGuestLeft(sessionId, player);
    }

    private void OnInviteResult(RemotePlayPlayer_t player, ERemoteClientLaunchResult result, string rawUrl)
    {
        string url = NormalizeClickableUrl(rawUrl);
        SteamVTableScanner.Log($"[InviteResult] Code={result}, GuestSlot={player.GuestID}, Group={player.OverlayPIDGroupID}, URL={url}");

        if (result == ERemoteClientLaunchResult.OK)
        {
            if (player.PlayerID.IsValidIndividual)
            {
                if (!string.IsNullOrEmpty(url))
                    _friendBackupUrls[player.PlayerID.Value] = url;

                string fname = _bridge.GetFriendPersonaName(player.PlayerID);
                Notify(
                    _settings.IsFrench ? $"Invitation envoyée à {fname}" : $"Invite sent to {fname}",
                    _settings.IsFrench ? "Invitation Steam Remote Play Together envoyée dans son chat !" : "Steam Remote Play Together invite card sent!",
                    isError: false);
            }
            else
            {
                uint slot = 0;
                foreach (var sent in _sentInvites)
                {
                    if (sent.PlayerID.AccountId == 0 && player.GuestID != 0 && sent.GuestID == player.GuestID)
                        slot = sent.GuestID;
                }
                for (int i = _sentInvites.Count - 1; i >= 0 && slot == 0; i--)
                {
                    if (_sentInvites[i].PlayerID.AccountId == 0 && !_guestLinkUrls.ContainsKey(_sentInvites[i].GuestID))
                        slot = _sentInvites[i].GuestID;
                }

                if (slot != 0)
                {
                    _guestLinkUrls[slot] = url;
                    if (_chatLinkFriends.TryGetValue(slot, out ulong friendId) && friendId != 0)
                    {
                        _friendBackupUrls[friendId] = url;
                        var fSteam = new CSteamID(friendId);
                        string msg = (_settings.IsFrench ? "Rejoins ma partie via Steam Remote Play : " : "Join my game with Steam Remote Play: ") + url;
                        bool chatSent = _bridge.ReplyToFriendMessage(fSteam, msg);
                        string fname = _bridge.GetFriendPersonaName(fSteam);
                        Notify(
                            chatSent
                                ? (_settings.IsFrench ? $"Lien envoyé à {fname} sur Steam" : $"Link sent to {fname} in Steam chat")
                                : (_settings.IsFrench ? $"Lien prêt pour {fname}" : $"Link ready for {fname}"),
                            chatSent
                                ? (_settings.IsFrench ? "Jeu Non-Steam : lien direct envoyé automatiquement dans son chat Steam." : "Non-Steam game: direct join link sent to Steam chat.")
                                : (_settings.IsFrench ? "Utilisez 'Copier le lien' pour lui envoyer manuellement." : "Use 'Copy link' to send it manually."),
                            isError: !chatSent);
                    }
                    else
                    {
                        OnGuestLinkReady?.Invoke(url, slot);
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < _sentInvites.Count; i++)
            {
                var sent = _sentInvites[i];
                bool isFriend = sent.PlayerID.AccountId != 0;
                if (sent.PlayerID == player.PlayerID && (isFriend || sent.GuestID == player.GuestID || player.GuestID == 0))
                {
                    if (isFriend) _friendBackupUrls.Remove(sent.PlayerID.Value);
                    else if (_chatLinkFriends.TryGetValue(sent.GuestID, out ulong fid)) _friendBackupUrls.Remove(fid);
                    _sentInvites.RemoveAt(i);
                    break;
                }
            }

            if (_guests.Count == 0 && _sentInvites.Count == 0 && _pendingInvites.Count == 0)
                EndSession(silent: true);

            Notify(
                _settings.IsFrench ? "Échec de l'invitation" : "Invite failed",
                SteamResultMessages.Describe(result, _settings.IsFrench),
                isError: true);
        }

        OnStateChanged?.Invoke();
    }

    private void SyncConnectedGuests(bool forceNow)
    {
        long now = Environment.TickCount64;
        if (!forceNow && _lastGuestSyncMs != 0 && now - _lastGuestSyncMs < 1000)
            return;
        _lastGuestSyncMs = now;

        var rcm = _bridge.RemoteManager;
        if (_desktopStreamingEnabled && !rcm.BStreamingDesktopToRemotePlayTogetherEnabled())
        {
            rcm.SetStreamingDesktopToRemotePlayTogetherEnabled(true);
        }

        if (_bridge.SteamRemotePlay == IntPtr.Zero) return;

        var connectedSessions = new HashSet<uint>();
        uint count = _bridge.GetRemotePlaySessionCount();
        for (uint i = 0; i < count && i < 64; i++)
        {
            uint sid = _bridge.GetRemotePlaySessionID((int)i);
            if (sid != 0) connectedSessions.Add(sid);
        }

        CSteamID me = _bridge.GetMySteamID();
        foreach (uint sid in connectedSessions)
        {
            var existing = _guests.FirstOrDefault(g => g.SessionId == sid);
            if (existing != null)
            {
                existing.MissingChecks = 0;
                continue;
            }

            CSteamID who = _bridge.GetRemotePlaySessionSteamID(sid);
            if (who == me) continue;

            if (_streamPlayers.TryGetValue(sid, out var knownPlayer))
            {
                RegisterConnectedGuest(knownPlayer, sid);
                continue;
            }

            if (who.AccountId != 0)
            {
                foreach (var sent in _sentInvites)
                {
                    if (sent.PlayerID == who)
                    {
                        RegisterConnectedGuest(sent, sid);
                        break;
                    }
                }
            }
        }

        for (int i = _guests.Count - 1; i >= 0; i--)
        {
            var g = _guests[i];
            if (g.SessionId == 0 || connectedSessions.Contains(g.SessionId)) continue;
            if (++g.MissingChecks >= 3)
            {
                HandleGuestLeft(g.SessionId, g.Player);
            }
        }
    }

    private void RegisterConnectedGuest(RemotePlayPlayer_t player, uint sessionId)
    {
        ulong key = ComputeGuestKey(player);
        var existing = _guests.FirstOrDefault(x => x.Key == key);
        if (existing != null)
        {
            existing.Player = player;
            existing.SessionId = sessionId;
            existing.MissingChecks = 0;
            ApplyGuestPermissions(existing);
            return;
        }

        ulong steamId = player.PlayerID.AccountId != 0
            ? player.PlayerID.Value
            : _chatLinkFriends.GetValueOrDefault(player.GuestID, 0UL);

        var (kbd, mouse, ctrl) = _settings.GetSavedFriendPermissions(steamId);
        if (AllGuestsMuted)
        {
            kbd = mouse = ctrl = false;
        }

        var guest = new ConnectedGuestInfo
        {
            Player = player,
            Key = key,
            SteamId = steamId,
            SessionId = sessionId,
            KeyboardEnabled = kbd,
            MouseEnabled = mouse,
            ControllerEnabled = ctrl,
            DeviceClientName = _bridge.GetRemotePlaySessionClientName(sessionId),
            FormFactor = _bridge.GetRemotePlaySessionFormFactor(sessionId),
            Resolution = _bridge.GetRemotePlaySessionResolution(sessionId)
        };

        _guests.Add(guest);
        if (player.GuestID != 0)
            _consumedGuestSlots.Add(player.GuestID);

        if (steamId != 0)
        {
            _settings.RecordRecentCoplay(steamId);
            _bridge.RequestUserInformation(new CSteamID(steamId), nameOnly: false);
        }

        ApplyGuestPermissions(guest);
        OnGuestConnectionEvent?.Invoke(guest, true);
        OnStateChanged?.Invoke();
    }

    private void HandleGuestLeft(uint sessionId, RemotePlayPlayer_t? player)
    {
        ulong key = player.HasValue ? ComputeGuestKey(player.Value) : 0;
        for (int i = 0; i < _guests.Count; i++)
        {
            var g = _guests[i];
            if ((sessionId != 0 && g.SessionId == sessionId) || (key != 0 && g.Key == key))
            {
                _guests.RemoveAt(i);
                _streamPlayers.Remove(g.SessionId);
                OnGuestConnectionEvent?.Invoke(g, false);
                OnStateChanged?.Invoke();
                return;
            }
        }
        if (sessionId != 0) _streamPlayers.Remove(sessionId);
    }

    public string GetGuestDisplayName(ConnectedGuestInfo g)
    {
        if (g.SteamId != 0)
        {
            string name = _bridge.GetFriendPersonaName(new CSteamID(g.SteamId));
            if (!string.IsNullOrWhiteSpace(name) && name != "[unknown]") return name;
        }
        if (!string.IsNullOrWhiteSpace(g.DeviceClientName))
            return _settings.IsFrench ? $"Invité #{g.Player.GuestID} ({g.DeviceClientName})" : $"Guest #{g.Player.GuestID} ({g.DeviceClientName})";
        return _settings.IsFrench ? $"Invité #{Math.Max(1u, g.Player.GuestID)}" : $"Guest #{Math.Max(1u, g.Player.GuestID)}";
    }

    private void Notify(string title, string detail, bool isError) =>
        OnBannerNotification?.Invoke(title, detail, isError);
}
