using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NeonPlay.Core;
using NeonPlay.Services;
using Forms = System.Windows.Forms;

namespace NeonPlay.UI;

public partial class MainWindow : Window
{
    private const int HOTKEY_LINK = 9101;
    private const int HOTKEY_KBD  = 9102;
    private const int HOTKEY_MOUSE = 9103;
    private const int HOTKEY_CTRL = 9104;
    private const int HOTKEY_TAKE = 9105;
    private const int HOTKEY_GIVE = 9106;

    private readonly AppSettingsService _settings = new();
    private readonly SteamClientBridge _bridge = new();
    private readonly RemotePlaySessionManager _session;
    private readonly DispatcherTimer _mainTimer;
    private readonly DispatcherTimer _bannerTimer;
    private readonly HudToastWindow _hudToast = new();

    private Forms.NotifyIcon? _trayIcon;
    private HwndSource? _hwndSource;
    private bool _hotkeysRegistered;
    private bool _offlineExpanded;
    private bool _openQrOnNextGuestLink;
    private bool _explicitExitRequested;
    private string _lastHeroArtworkPath = "";
    private int _uiRefreshCounter;

    public MainWindow(bool startMinimized, uint forcedAppId)
    {
        InitializeComponent();

        _session = new RemotePlaySessionManager(_bridge, _settings)
        {
            ForcedNonSteamAppId = forcedAppId
        };

        Topmost = _settings.Data.AlwaysOnTop;
        InitializeTrayIcon();

        _session.OnStateChanged += () => Dispatcher.InvokeAsync(RefreshAllViews);
        _session.OnBannerNotification += (title, detail, isErr) => Dispatcher.InvokeAsync(() => ShowInlineBanner(title, detail, isErr));
        _session.OnGuestConnectionEvent += (guest, joined) => Dispatcher.InvokeAsync(() => HandleGuestJoinOrLeave(guest, joined));
        _session.OnGuestLinkReady += (url, slot) => Dispatcher.InvokeAsync(() => HandleNewGuestLinkReady(url, slot));

        SteamLibraryScanner.OnStoreAppNameResolved += (appId, resolvedName) => Dispatcher.InvokeAsync(() =>
        {
            _settings.Data.CachedSteamAppNames[appId] = resolvedName;
            _settings.Save();
            BuildFriendsListView();
            RefreshHeroStage();
        });

        SteamVTableScanner.OnLogLine += line => Dispatcher.InvokeAsync(() =>
        {
            BoxDiagnosticLogs.AppendText(line + Environment.NewLine);
            BoxDiagnosticLogs.ScrollToEnd();
        });

        foreach (string existing in SteamVTableScanner.GetLogs())
            BoxDiagnosticLogs.AppendText(existing + Environment.NewLine);

        _bannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _bannerTimer.Tick += (_, _) =>
        {
            _bannerTimer.Stop();
            InlineBanner.Visibility = Visibility.Collapsed;
        };

        _mainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _mainTimer.Tick += OnMainTimerTick;
        _mainTimer.Start();

        SyncSettingsControls();
        ApplyLocalization();
        TryConnectSteam();
        RefreshAllViews();

        if (startMinimized)
        {
            WindowState = WindowState.Minimized;
            Hide();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyModernDarkWindowFrame(hwnd);
        Win32Interop.ApplyWindowCaptureShield(hwnd, _settings.Data.PrivacyShieldEnabled);

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        RegisterGlobalHotkeys(hwnd);
    }

    private void RegisterGlobalHotkeys(IntPtr hwnd)
    {
        if (_hotkeysRegistered || hwnd == IntPtr.Zero) return;
        uint mods = Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_NOREPEAT;
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_LINK, mods, 'L');
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_KBD, mods, 'K');
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_MOUSE, mods, 'M');
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_CTRL, mods, 'C');
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_TAKE, mods, 'D');
        Win32Interop.RegisterHotKey(hwnd, HOTKEY_GIVE, mods, 'G');
        _hotkeysRegistered = true;
    }

    private void UnregisterGlobalHotkeys()
    {
        if (!_hotkeysRegistered || _hwndSource == null) return;
        IntPtr hwnd = _hwndSource.Handle;
        foreach (int id in new[] { HOTKEY_LINK, HOTKEY_KBD, HOTKEY_MOUSE, HOTKEY_CTRL, HOTKEY_TAKE, HOTKEY_GIVE })
            Win32Interop.UnregisterHotKey(hwnd, id);
        _hotkeysRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            HandleGlobalHotkey(id);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void HandleGlobalHotkey(int id)
    {
        bool fr = _settings.IsFrench;
        switch (id)
        {
            case HOTKEY_LINK:
                string existing = _session.GetLatestActiveGuestLink();
                if (!string.IsNullOrEmpty(existing))
                {
                    CopyLinkToClipboard(existing);
                    TriggerHudToast(
                        fr ? "Lien Invité copié" : "Guest Link copied",
                        existing,
                        Color.FromRgb(0x00, 0xE5, 0xFF));
                }
                else if (_bridge.GetRunningGameID().IsValid)
                {
                    _session.CreateGuestInviteLink();
                }
                break;

            case HOTKEY_KBD:
                if (_session.Guests.Count > 0)
                {
                    bool next = !_session.Guests.All(g => g.KeyboardEnabled);
                    _session.SetAllGuestsPeripheral(0, next);
                    if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayHotkeyToggle(next);
                    TriggerHudToast(
                        fr ? $"Clavier Invités : {(next ? "ACTIVÉ" : "DÉSACTIVÉ")}" : $"Guests Keyboard: {(next ? "ON" : "OFF")}",
                        "Ctrl+Alt+K",
                        next ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B));
                }
                break;

            case HOTKEY_MOUSE:
                if (_session.Guests.Count > 0)
                {
                    bool next = !_session.Guests.All(g => g.MouseEnabled);
                    _session.SetAllGuestsPeripheral(1, next);
                    if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayHotkeyToggle(next);
                    TriggerHudToast(
                        fr ? $"Souris Invités : {(next ? "ACTIVÉE" : "DÉSACTIVÉE")}" : $"Guests Mouse: {(next ? "ON" : "OFF")}",
                        "Ctrl+Alt+M",
                        next ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B));
                }
                break;

            case HOTKEY_CTRL:
                if (_session.Guests.Count > 0)
                {
                    bool next = !_session.Guests.All(g => g.ControllerEnabled);
                    _session.SetAllGuestsPeripheral(2, next);
                    if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayHotkeyToggle(next);
                    TriggerHudToast(
                        fr ? $"Manettes Invités : {(next ? "ACTIVÉES" : "DÉSACTIVÉES")}" : $"Guests Controllers: {(next ? "ON" : "OFF")}",
                        "Ctrl+Alt+C",
                        next ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B));
                }
                break;

            case HOTKEY_TAKE:
                if (_session.Guests.Count > 0)
                {
                    _session.TakeAllControl();
                    if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayHotkeyToggle(false);
                    TriggerHudToast(
                        fr ? "Pause Hôte : Contrôles invités coupés" : "Host Pause: All guest inputs muted",
                        fr ? "Ctrl+Alt+G pour rendre les contrôles" : "Press Ctrl+Alt+G to restore controls",
                        Color.FromRgb(0xEF, 0x44, 0x44));
                }
                break;

            case HOTKEY_GIVE:
                if (_session.Guests.Count > 0)
                {
                    _session.GiveBackControl();
                    if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayHotkeyToggle(true);
                    TriggerHudToast(
                        fr ? "Contrôles rendus aux invités" : "Guest controls restored",
                        "Ctrl+Alt+G",
                        Color.FromRgb(0x10, 0xB9, 0x81));
                }
                break;
        }
    }

    private void OnMainTimerTick(object? sender, EventArgs e)
    {
        if (!_bridge.IsInitialized)
        {
            if (++_uiRefreshCounter % 10 == 0)
            {
                if (TryConnectSteam())
                    RefreshAllViews();
            }
            return;
        }

        _session.Tick();

        if (++_uiRefreshCounter % 6 == 0)
        {
            RefreshHeroStage();
            UpdateTabCounters();
            if (TabGuests.IsChecked == true && _session.Guests.Count > 0)
                BuildGuestsAndControllersView();
        }
    }

    private bool TryConnectSteam()
    {
        bool ok = _bridge.TryInitialize();
        UpdateEngineSummary();
        return ok;
    }

    // ==================== LOCALIZATION & SETTINGS ====================
    private void SyncSettingsControls()
    {
        BoxCustomTitle.Text = _settings.Data.CustomAppTitle;
        BoxCustomBadge.Text = _settings.Data.CustomAppBadge;
        ChkPrivacyShield.IsChecked = _settings.Data.PrivacyShieldEnabled;
        ChkHudOverlay.IsChecked = _settings.Data.InGameHudNotifications;
        ChkSoundFx.IsChecked = _settings.Data.SoundEffectsEnabled;
        ChkAutoFocusGame.IsChecked = _settings.Data.AutoFocusGameOnJoin;
        ChkStartWindows.IsChecked = AppSettingsService.GetStartWithWindows();
        ApplyCustomBranding();
        UpdateHeaderShieldBadge();
    }

    private string FullAppBrandName =>
        string.IsNullOrWhiteSpace(_settings.Data.CustomAppBadge)
            ? _settings.Data.CustomAppTitle
            : $"{_settings.Data.CustomAppTitle} {_settings.Data.CustomAppBadge}";

    private void ApplyCustomBranding()
    {
        string main = string.IsNullOrWhiteSpace(_settings.Data.CustomAppTitle) ? "NEON" : _settings.Data.CustomAppTitle.Trim();
        string badge = (_settings.Data.CustomAppBadge ?? "").Trim();

        TxtBrandMain.Text = main;
        TxtBrandBadge.Text = badge;
        BadgeBrandBox.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;

        if (main.Equals("NEON", StringComparison.OrdinalIgnoreCase) && badge.Equals("PLAY", StringComparison.OrdinalIgnoreCase))
            Title = "Neon Play";
        else
            Title = string.IsNullOrEmpty(badge) ? main : $"{main} {badge}";

        if (_trayIcon != null)
        {
            string tip = Title.Length > 60 ? Title[..60] : Title;
            _trayIcon.Text = tip;
        }
    }

    private void UpdateHeaderShieldBadge()
    {
        bool on = _settings.Data.PrivacyShieldEnabled;
        bool fr = _settings.IsFrench;
        TxtHeaderShield.Text = on
            ? (fr ? "Anti-Capture ON" : "Shield ON")
            : (fr ? "Visible sur Stream" : "Visible on Stream");
        TxtHeaderShield.Foreground = new SolidColorBrush(on ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0xFB, 0xBF, 0x24));
        BtnHeaderShield.Background = new SolidColorBrush(on ? Color.FromRgb(0x10, 0x29, 0x25) : Color.FromRgb(0x2E, 0x20, 0x0C));
        BtnHeaderShield.BorderBrush = new SolidColorBrush(on ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B));
        IconPinPath.Fill = new SolidColorBrush(Topmost ? Color.FromRgb(0x00, 0xE5, 0xFF) : Color.FromRgb(0x94, 0xA3, 0xB8));
    }

    private void ApplyLocalization()
    {
        bool fr = _settings.IsFrench;
        BtnLang.Content = fr ? "FR" : "EN";

        BtnCreateGuestLink.Content = fr ? "Créer un Lien Invité" : "Create Guest Link";
        BtnShowQr.Content = "QR Code";
        BtnQuickExe.Content = fr ? "Lancer .EXE" : "Run .EXE";
        BtnEndSession.Content = fr ? "Fin de Session" : "End Session";

        TabFriends.Content = fr ? "Amis" : "Friends";
        TabLauncher.Content = fr ? "Lanceur" : "Launcher";
        TabEngine.Content = fr ? "HUD & Moteur" : "HUD & Engine";
        UpdateTabCounters();

        TxtSearchPlaceholder.Text = fr
            ? "Rechercher un ami ou un jeu en cours..."
            : "Search a friend or currently played game...";

        LblSecBranding.Text = fr ? "IDENTITÉ & NOM DE L'APPLICATION" : "APP NAME & BRANDING";
        LblBrandDesc.Text = fr
            ? "Renommez librement votre application (titre, badge, barre des tâches et HUD en jeu) :"
            : "Freely rename your application (header title, badge, taskbar title, and in-game HUD):";
        BtnApplyBrand.Content = fr ? "Appliquer" : "Apply";

        LblSecFeatures.Text = fr ? "PARAMÈTRES & FONCTIONNALITÉS" : "SETTINGS & FEATURES";
        LblOptShield.Text = fr ? "Bouclier Anti-Capture Stream (WDA_EXCLUDEFROMCAPTURE)" : "Stream Capture Privacy Shield (WDA_EXCLUDEFROMCAPTURE)";
        LblOptShieldDesc.Text = fr
            ? "Rend cette fenêtre et vos QR codes totalement invisibles pour les invités même en partage d'écran complet."
            : "Makes this window and your QR codes completely invisible to guests even during full-screen desktop sharing.";

        LblOptHud.Text = fr ? "Overlay Gaming HUD en jeu" : "In-Game Gaming HUD Overlay";
        LblOptHudDesc.Text = fr
            ? "Affiche une notification transparente en haut à droite sans voler le focus du jeu."
            : "Displays a sleek click-through notification at the top-right without stealing game focus.";
        BtnTestHud.Content = fr ? "Tester" : "Test";

        LblOptSound.Text = fr ? "Effets Sonores Synthétisés" : "Synthesized Sound FX";
        LblOptSoundDesc.Text = fr
            ? "Joue un signal audio discret lorsqu'un invité rejoint, quitte ou via raccourci."
            : "Plays a subtle chime when guests join, leave, or toggle controls.";

        LblOptFocus.Text = fr ? "Auto-Focus sur la fenêtre du jeu" : "Auto-Focus Game Window on Join";
        LblOptFocusDesc.Text = fr
            ? "Remet automatiquement votre jeu au premier plan dès qu'un joueur se connecte."
            : "Automatically brings your game window back to the foreground when a guest joins.";

        LblOptStartup.Text = fr ? "Démarrer avec Windows (Barre système)" : "Start with Windows (System Tray)";
        LblOptStartupDesc.Text = fr
            ? "Lance Neon Play en arrière-plan à l'ouverture de session."
            : "Starts Neon Play minimized in the system tray when signing in.";

        LblSecHotkeys.Text = fr ? "RACCOURCIS GLOBAUX EN JEU" : "IN-GAME GLOBAL SHORTCUTS";
        LblSecInspector.Text = fr ? "INSPECTEUR BINAIRE STEAM AUTO-ADAPTATIF" : "SELF-HEALING STEAM BINARY INSPECTOR";
        BtnCopyLogs.Content = fr ? "Copier les logs" : "Copy logs";
        TxtFooterHotkeys.Text = fr ? "Ctrl+Alt+L : Copier lien rapide" : "Ctrl+Alt+L : Quick copy guest link";

        BuildHotkeysReference();
        UpdateHeaderShieldBadge();
        UpdateEngineSummary();
    }

    private void BuildHotkeysReference()
    {
        PanelHotkeysDoc.Children.Clear();
        bool fr = _settings.IsFrench;
        (string Key, string Desc)[] items =
        [
            ("Ctrl + Alt + L", fr ? "Copier ou créer instantanément un lien invité" : "Copy or create a guest invite link"),
            ("Ctrl + Alt + K", fr ? "Activer / couper le Clavier pour tous les invités" : "Toggle Keyboard for all guests"),
            ("Ctrl + Alt + M", fr ? "Activer / couper la Souris pour tous les invités" : "Toggle Mouse for all guests"),
            ("Ctrl + Alt + C", fr ? "Activer / couper les Manettes pour tous les invités" : "Toggle Controllers for all guests"),
            ("Ctrl + Alt + D", fr ? "Pause Hôte : couper tous les contrôles invités" : "Host Pause: mute all guest controls"),
            ("Ctrl + Alt + G", fr ? "Rendre les contrôles tels qu'avant la pause" : "Restore guest controls as before pause")
        ];

        foreach (var (key, desc) in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x16, 0x28)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x3D, 0x66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = key,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF))
                }
            };
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);
            row.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            PanelHotkeysDoc.Children.Add(row);
        }
    }

    private void UpdateEngineSummary()
    {
        bool fr = _settings.IsFrench;
        if (!_bridge.IsInitialized)
        {
            FooterStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            TxtEngineSummary.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            TxtEngineSummary.Text = _bridge.Status switch
            {
                ESteamInitStatus.SteamNotFound => fr ? "Installation Steam 64-bit introuvable." : "64-bit Steam installation not found.",
                ESteamInitStatus.NotSignedIn => fr ? "Steam est ouvert mais aucun compte n'est connecté." : "Steam is running, waiting for user sign-in...",
                ESteamInitStatus.MethodsMissing => fr ? "Certaines méthodes internes Steam ont changé." : "Required internal Steam methods changed.",
                _ => fr ? "En attente du démarrage de Steam..." : "Waiting for Steam client to start..."
            };
            TxtFooterAccount.Text = fr ? "Steam hors-ligne · Veille automatique active" : "Steam offline · Auto-reconnect active";
            return;
        }

        FooterStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        TxtEngineSummary.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
        TxtEngineSummary.Text = fr
            ? $"Moteur Dual-Layer Actif · Slots SteamUI [RCM=#{_bridge.RemoteManager.EngineSlot}, Shortcuts=#{_bridge.Shortcuts.EngineSlot}, Input=#{_bridge.Controllers.EngineSlot}] · {_bridge.RemoteManager.VTable.Methods.Count} méthodes RCM résolues par nom x64"
            : $"Dual-Layer Engine Active · SteamUI Slots [RCM=#{_bridge.RemoteManager.EngineSlot}, Shortcuts=#{_bridge.Shortcuts.EngineSlot}, Input=#{_bridge.Controllers.EngineSlot}] · {_bridge.RemoteManager.VTable.Methods.Count} RCM methods resolved by x64 name";

        TxtFooterAccount.Text = $"{_bridge.GetMyPersonaName()} · Steam x64 Connecté";
    }

    // ==================== VIEWS REFRESH ====================
    private void RefreshAllViews()
    {
        RefreshHeroStage();
        UpdateTabCounters();
        UpdateEngineSummary();
        BuildWaitingInvitesStrip();
        BuildFriendsListView();
        BuildGuestsAndControllersView();
        BuildLauncherView();
    }

    private void UpdateTabCounters()
    {
        bool fr = _settings.IsFrench;
        int gCount = _session.Guests.Count;
        TabGuests.Content = fr ? $"Invités ({gCount})" : $"Guests ({gCount})";
    }

    private void RefreshHeroStage()
    {
        bool fr = _settings.IsFrench;

        if (!_bridge.IsInitialized)
        {
            SetHeroBadge(fr ? "EN ATTENTE DE STEAM" : "WAITING FOR STEAM", Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0x2E, 0x20, 0x0C));
            TxtGameTitle.Text = fr ? "Démarrez Steam pour commencer" : "Start Steam to begin";
            TxtGameSubtitle.Text = fr
                ? "Neon Play se connectera automatiquement dès que Steam sera ouvert et connecté."
                : "Neon Play will connect automatically as soon as Steam is running and signed in.";
            BtnCreateGuestLink.IsEnabled = false;
            BtnShowQr.IsEnabled = false;
            BtnQuickExe.IsEnabled = false;
            BtnScreenShare.IsEnabled = false;
            BtnEndSession.Visibility = Visibility.Collapsed;
            TxtSessionStats.Text = "";
            return;
        }

        CGameID running = _bridge.GetRunningGameID();
        bool isScreenShare = _session.IsOurScreenShare(running);
        bool isTempProg = _session.IsOurTempProgram(running);
        string? tempName = isTempProg ? _session.ActiveTempProgram?.Name : null;

        BtnQuickExe.IsEnabled = _bridge.Shortcuts.CanAddTemporary;
        BtnScreenShare.IsEnabled = _bridge.Shortcuts.CanAddTemporary;
        BtnScreenShare.Content = (isScreenShare || _session.IsScreenShareStarting)
            ? (fr ? "Stopper Partage d'Écran" : "Stop Screen Share")
            : (fr ? "Partager l'Écran" : "Share My Screen");

        if (_session.IsScreenShareStarting || _session.IsTempProgramStarting)
        {
            SetHeroBadge(fr ? "DÉMARRAGE EN COURS..." : "STARTING VIA STEAM...", Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0x0E, 0x27, 0x3D));
            TxtGameTitle.Text = _session.IsScreenShareStarting
                ? (fr ? "Initialisation du Partage d'Écran..." : "Initializing Screen Share...")
                : (_session.ActiveTempProgram?.Name ?? "...");
            TxtGameSubtitle.Text = fr ? "Steam prépare l'environnement de streaming..." : "Steam is preparing the streaming session...";
            BtnCreateGuestLink.IsEnabled = false;
            BtnShowQr.IsEnabled = false;
            return;
        }

        if (!running.IsValid)
        {
            SetHeroBadge(fr ? "AUCUN JEU EN COURS" : "NO GAME RUNNING", Color.FromRgb(0x94, 0xA3, 0xB8), Color.FromRgb(0x16, 0x20, 0x36));
            TxtGameTitle.Text = fr ? "Prêt à lancer une partie" : "Ready to start a game";
            TxtGameSubtitle.Text = fr
                ? "Lancez n'importe quel jeu depuis l'onglet Lanceur, un fichier .EXE externe, ou activez Partager l'Écran (Game Pass / Bureau)."
                : "Start any game from the Launcher tab, run an external .EXE, or click Share My Screen (Game Pass / Desktop).";
            BtnCreateGuestLink.IsEnabled = false;
            BtnShowQr.IsEnabled = false;
            BtnEndSession.Visibility = _session.IsSessionActive ? Visibility.Visible : Visibility.Collapsed;
            TxtSessionStats.Text = "";
            ClearHeroBackdrop();
            return;
        }

        BtnCreateGuestLink.IsEnabled = true;
        BtnShowQr.IsEnabled = true;
        BtnEndSession.Visibility = (_session.IsSessionActive || isScreenShare) ? Visibility.Visible : Visibility.Collapsed;

        TxtGameTitle.Text = running.IsSteamApp
            ? (SteamLibraryScanner.ResolveAnySteamAppName(_bridge, _settings, running.AppId) is { Length: > 0 } resolvedTitle
                ? resolvedTitle
                : SteamLibraryScanner.ResolveGameDisplayName(_bridge, running, tempName, isScreenShare, fr))
            : SteamLibraryScanner.ResolveGameDisplayName(_bridge, running, tempName, isScreenShare, fr);

        bool isPureSteamApp = running.IsSteamApp && running.AppId != _session.ForcedNonSteamAppId;
        if (_session.IsSessionActive)
        {
            SetHeroBadge(fr ? "STREAM EN DIRECT" : "LIVE STREAM ACTIVE", Color.FromRgb(0x00, 0xE5, 0xFF), Color.FromRgb(0x0E, 0x2A, 0x3F));
            string dur = "";
            if (_session.SessionStartedAt.HasValue)
            {
                var elapsed = DateTimeOffset.Now - _session.SessionStartedAt.Value;
                dur = elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}h{elapsed.Minutes:D2}" : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
            }
            int g = _session.Guests.Count;
            TxtSessionStats.Text = fr
                ? $"{dur} · {g} {(g > 1 ? "invités" : "invité")} · Grp #{_session.CurrentGroupId}"
                : $"{dur} · {g} {(g == 1 ? "guest" : "guests")} · Grp #{_session.CurrentGroupId}";
        }
        else
        {
            SetHeroBadge(fr ? "PRÊT À PARTAGER" : "READY TO SHARE", Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0x10, 0x2C, 0x24));
            TxtSessionStats.Text = isPureSteamApp ? $"AppID {running.AppId}" : (fr ? "Mode Raccourci / Bureau" : "Shortcut / Desktop Mode");
        }

        if (isPureSteamApp)
        {
            TxtGameSubtitle.Text = fr
                ? "Isolation Fenêtre Active · Vos invités voient et entendent uniquement le jeu (jamais votre bureau)."
                : "Window Isolation Active · Guests only see and hear the game window (never your desktop).";
        }
        else if (isScreenShare)
        {
            TxtGameSubtitle.Text = fr
                ? "Partage d'Écran Complet (Game Pass / Bureau) · La fenêtre Neon Play est masquée par le Bouclier Anti-Capture."
                : "Full Desktop Share (Game Pass / Desktop) · The Neon Play window is hidden from guests by the Privacy Shield.";
        }
        else
        {
            TxtGameSubtitle.Text = fr
                ? "Jeu Non-Steam avec Audio · Gardez le jeu au premier plan (cette fenêtre reste invisible grâce au Bouclier)."
                : "Non-Steam Game with Audio · Keep the game in front (this window stays hidden from stream via Privacy Shield).";
        }

        string? art = SteamLibraryScanner.FindGameArtwork(_bridge.SteamDirectory, running, _bridge.GetMySteamID().AccountId, preferWideHero: true);
        if (!string.IsNullOrEmpty(art) && File.Exists(art))
        {
            if (!string.Equals(_lastHeroArtworkPath, art, StringComparison.OrdinalIgnoreCase))
            {
                _lastHeroArtworkPath = art;
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(art);
                    bmp.EndInit();
                    bmp.Freeze();
                    HeroArtBackdrop.Background = new ImageBrush(bmp)
                    {
                        Stretch = Stretch.UniformToFill,
                        AlignmentY = AlignmentY.Center
                    };
                }
                catch { ClearHeroBackdrop(); }
            }
        }
        else
        {
            ClearHeroBackdrop();
        }
    }

    private void ClearHeroBackdrop()
    {
        _lastHeroArtworkPath = "";
        HeroArtBackdrop.Background = null;
    }

    private void SetHeroBadge(string text, Color fg, Color bg)
    {
        TxtHeroBadge.Text = text;
        TxtHeroBadge.Foreground = new SolidColorBrush(fg);
        HeroStatusDot.Fill = new SolidColorBrush(fg);
        HeroStatusBadge.BorderBrush = new SolidColorBrush(fg);
        HeroStatusBadge.Background = new SolidColorBrush(bg);
    }

    // ==================== TAB 1: WAITING INVITES & FRIENDS LIST ====================
    private void BuildWaitingInvitesStrip()
    {
        PanelWaitingInvites.Children.Clear();
        if (!_bridge.IsInitialized)
        {
            PanelWaitingInvites.Visibility = Visibility.Collapsed;
            return;
        }

        var waiting = _session.GetWaitingInvites();
        if (waiting.Count == 0)
        {
            PanelWaitingInvites.Visibility = Visibility.Collapsed;
            return;
        }

        PanelWaitingInvites.Visibility = Visibility.Visible;
        bool fr = _settings.IsFrench;

        foreach (var w in waiting)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x11, 0x22, 0x3D)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xB8, 0xD9)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var dock = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            if (!string.IsNullOrEmpty(w.Url))
            {
                var btnCopy = new Button
                {
                    Content = fr ? "Copier" : "Copy",
                    Style = (Style)FindResource("NeonSecondaryButton"),
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 5, 0)
                };
                string urlCapture = w.Url;
                btnCopy.Click += (_, _) =>
                {
                    CopyLinkToClipboard(urlCapture);
                    btnCopy.Content = fr ? "Copié" : "Copied";
                };
                actions.Children.Add(btnCopy);

                var btnQr = new Button
                {
                    Content = "QR",
                    Style = (Style)FindResource("NeonSecondaryButton"),
                    Padding = new Thickness(8, 4, 8, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 5, 0)
                };
                uint slotCapture = w.GuestId;
                ulong friendCapture = w.FriendSteamId;
                btnQr.Click += (_, _) => OpenQrModal(urlCapture, friendCapture, slotCapture);
                actions.Children.Add(btnQr);
            }

            var btnCancel = new Button
            {
                Content = "✕",
                Style = (Style)FindResource("NeonDangerButton"),
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11.5
            };
            ulong fCancel = w.FriendSteamId;
            uint gCancel = w.GuestId;
            btnCancel.Click += (_, _) => _session.CancelWaitingInvite(fCancel, gCancel);
            actions.Children.Add(btnCancel);

            dock.Children.Add(actions);

            string label = w.FriendSteamId != 0
                ? (fr ? $"En attente de {_bridge.GetFriendPersonaName(new CSteamID(w.FriendSteamId))}" : $"Waiting for {_bridge.GetFriendPersonaName(new CSteamID(w.FriendSteamId))}")
                : (fr ? $"Lien Invité #{w.GuestId} prêt" : $"Guest Link #{w.GuestId} ready");

            var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            leftStack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            leftStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(w.Url)
                    ? (fr ? "Génération du lien Steam..." : "Generating Steam link...")
                    : w.Url,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            dock.Children.Add(leftStack);

            card.Child = dock;
            PanelWaitingInvites.Children.Add(card);
        }
    }

    private sealed record FriendEntryVm(
        CSteamID Id,
        string Name,
        string Nickname,
        EPersonaState State,
        string GameName,
        bool IsPinned,
        long RecentCoplayTs);

    private void BuildFriendsListView()
    {
        PanelFriendsList.Children.Clear();
        bool fr = _settings.IsFrench;

        if (!_bridge.IsInitialized)
        {
            PanelFriendsList.Children.Add(CreateEmptyStateCard(
                fr ? "Client Steam non connecté" : "Steam Client Not Connected",
                fr ? "Ouvrez Steam et connectez-vous à votre compte pour voir vos amis en direct." : "Open Steam and sign in to view and invite your friends live."));
            return;
        }

        string query = BoxFriendSearch.Text.Trim();
        int count = _bridge.GetFriendCount();
        var all = new List<FriendEntryVm>(Math.Max(0, count));

        for (int i = 0; i < count; i++)
        {
            CSteamID fid = _bridge.GetFriendByIndex(i);
            if (!fid.IsValidIndividual) continue;

            string name = _bridge.GetFriendPersonaName(fid);
            string nick = _bridge.GetPlayerNickname(fid);
            EPersonaState state = _bridge.GetFriendPersonaState(fid);

            string playingGame = "";
            bool isPlayingAny = false;
            if (_bridge.GetFriendGamePlayed(fid, out var gInfo) && gInfo.GameID.IsValid)
            {
                isPlayingAny = true;
                playingGame = gInfo.GameID.IsSteamApp
                    ? SteamLibraryScanner.ResolveAnySteamAppName(_bridge, _settings, gInfo.GameID.AppId)
                    : (fr ? "Jeu Non-Steam" : "Non-Steam Game");
            }

            if (!string.IsNullOrEmpty(query))
            {
                bool match = name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             nick.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             playingGame.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
            }

            bool pinned = _settings.IsFriendPinned(fid.Value);
            long recent = _settings.Data.RecentCoplayUnix.GetValueOrDefault(fid.Value, 0L);
            all.Add(new FriendEntryVm(fid, name, nick, state, isPlayingAny ? (string.IsNullOrWhiteSpace(playingGame) ? "__INGAME__" : playingGame) : "", pinned, recent));
        }

        var pinnedList = all.Where(f => f.IsPinned)
            .OrderByDescending(f => !string.IsNullOrEmpty(f.GameName))
            .ThenByDescending(f => f.State != EPersonaState.Offline)
            .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var recentList = all.Where(f => !f.IsPinned && f.RecentCoplayTs > 0 && f.State != EPersonaState.Offline)
            .OrderByDescending(f => f.RecentCoplayTs)
            .Take(6)
            .ToList();
        var recentSet = recentList.Select(r => r.Id.Value).ToHashSet();

        var onlineList = all.Where(f => !f.IsPinned && !recentSet.Contains(f.Id.Value) && f.State != EPersonaState.Offline && f.State != EPersonaState.Invisible)
            .OrderByDescending(f => !string.IsNullOrEmpty(f.GameName))
            .ThenBy(f => f.State == EPersonaState.Online ? 0 : 1)
            .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var offlineList = all.Where(f => !f.IsPinned && (f.State == EPersonaState.Offline || f.State == EPersonaState.Invisible))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (pinnedList.Count > 0)
        {
            PanelFriendsList.Children.Add(CreateSectionHeader(fr ? $"ÉPINGLÉS ({pinnedList.Count})" : $"PINNED ({pinnedList.Count})"));
            foreach (var f in pinnedList) PanelFriendsList.Children.Add(CreateFriendCard(f));
        }

        if (recentList.Count > 0)
        {
            PanelFriendsList.Children.Add(CreateSectionHeader(fr ? "JOUÉ RÉCEMMENT ENSEMBLE" : "PLAYED WITH RECENTLY"));
            foreach (var f in recentList) PanelFriendsList.Children.Add(CreateFriendCard(f));
        }

        PanelFriendsList.Children.Add(CreateSectionHeader(fr ? $"EN LIGNE ({onlineList.Count})" : $"ONLINE ({onlineList.Count})"));
        if (onlineList.Count == 0 && pinnedList.Count == 0 && recentList.Count == 0)
        {
            PanelFriendsList.Children.Add(new TextBlock
            {
                Text = fr ? "Aucun ami en ligne ne correspond à la recherche." : "No online friends match your search.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                FontSize = 12,
                Margin = new Thickness(4, 4, 4, 12)
            });
        }
        else
        {
            foreach (var f in onlineList) PanelFriendsList.Children.Add(CreateFriendCard(f));
        }

        if (offlineList.Count > 0)
        {
            bool showOffline = _offlineExpanded || !string.IsNullOrEmpty(query);
            var toggleOffline = new Button
            {
                Content = showOffline
                    ? (fr ? $"▾ HORS-LIGNE / INVISIBLES ({offlineList.Count})" : $"▾ OFFLINE / INVISIBLE ({offlineList.Count})")
                    : (fr ? $"▸ HORS-LIGNE / INVISIBLES ({offlineList.Count}) — cliquer pour afficher" : $"▸ OFFLINE / INVISIBLE ({offlineList.Count}) — click to expand"),
                Style = (Style)FindResource("NeonSecondaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 6),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
            };
            toggleOffline.Click += (_, _) =>
            {
                _offlineExpanded = !_offlineExpanded;
                BuildFriendsListView();
            };
            PanelFriendsList.Children.Add(toggleOffline);

            if (showOffline)
            {
                foreach (var f in offlineList)
                    PanelFriendsList.Children.Add(CreateFriendCard(f));
            }
        }
    }

    private UIElement CreateFriendCard(FriendEntryVm f)
    {
        bool fr = _settings.IsFrench;
        bool inGame = !string.IsNullOrEmpty(f.GameName);
        bool isOnline = f.State != EPersonaState.Offline && f.State != EPersonaState.Invisible;

        Color statusCol = inGame
            ? Color.FromRgb(0x10, 0xB9, 0x81)
            : isOnline
                ? (f.State == EPersonaState.Online ? Color.FromRgb(0x00, 0xE5, 0xFF) : Color.FromRgb(0xF5, 0x9E, 0x0B))
                : Color.FromRgb(0x47, 0x55, 0x69);

        var card = new Border
        {
            Background = (Brush)FindResource("BrushCard"),
            BorderBrush = (Brush)FindResource("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 5)
        };

        var dock = new DockPanel();

        var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightStack, Dock.Right);

        var btnPin = new Button
        {
            Content = f.IsPinned ? "★" : "☆",
            Style = (Style)FindResource("TitleBarButton"),
            Width = 28,
            Height = 28,
            FontSize = 14,
            Foreground = new SolidColorBrush(f.IsPinned ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0x64, 0x74, 0x8B)),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = fr ? "Épingler en haut" : "Pin to top"
        };
        ulong sidCapture = f.Id.Value;
        btnPin.Click += (_, _) =>
        {
            _settings.TogglePinFriend(sidCapture);
            BuildFriendsListView();
        };
        rightStack.Children.Add(btnPin);

        var btnInvite = new Button
        {
            Content = fr ? "Inviter" : "Invite",
            Style = (Style)FindResource("NeonSecondaryButton"),
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            IsEnabled = _bridge.GetRunningGameID().IsValid
        };
        CSteamID idCapture = f.Id;
        btnInvite.Click += (_, _) => _session.SendFriendInvite(idCapture);
        rightStack.Children.Add(btnInvite);
        dock.Children.Add(rightStack);

        var avatarGrid = new Grid { Width = 38, Height = 38, Margin = new Thickness(0, 0, 11, 0) };
        var avatarBorder = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
            BorderBrush = new SolidColorBrush(statusCol),
            BorderThickness = new Thickness(1.4),
            ClipToBounds = true
        };
        var bmp = _bridge.GetAvatarBitmap(f.Id);
        if (bmp != null)
        {
            avatarBorder.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
        }
        else
        {
            avatarBorder.Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(f.Name) ? "?" : f.Name[..1].ToUpperInvariant(),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        avatarGrid.Children.Add(avatarBorder);
        avatarGrid.Children.Add(new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(statusCol),
            Stroke = new SolidColorBrush(Color.FromRgb(0x14, 0x1E, 0x33)),
            StrokeThickness = 1.8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -2, -2)
        });
        DockPanel.SetDock(avatarGrid, Dock.Left);
        dock.Children.Add(avatarGrid);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        string displayName = string.IsNullOrWhiteSpace(f.Nickname) ? f.Name : $"{f.Name} ({f.Nickname})";
        textStack.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(isOnline ? Color.FromRgb(0xF8, 0xFA, 0xFC) : Color.FromRgb(0x94, 0xA3, 0xB8)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        string subText = inGame
            ? (f.GameName == "__INGAME__"
                ? (fr ? "En jeu..." : "In a game...")
                : (fr ? $"En jeu : {f.GameName}" : $"Playing {f.GameName}"))
            : DescribePersonaState(f.State, fr);

        textStack.Children.Add(new TextBlock
        {
            Text = subText,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(statusCol),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        dock.Children.Add(textStack);
        card.Child = dock;
        return card;
    }

    private static string DescribePersonaState(EPersonaState s, bool fr) => s switch
    {
        EPersonaState.Online or EPersonaState.LookingToPlay or EPersonaState.LookingToTrade => fr ? "En ligne" : "Online",
        EPersonaState.Busy => fr ? "Occupé" : "Busy",
        EPersonaState.Away or EPersonaState.Snooze => fr ? "Absent" : "Away",
        _ => fr ? "Hors-ligne (ou Invisible)" : "Offline (or Invisible)"
    };

    // ==================== TAB 2: CONNECTED GUESTS & CONTROLLER ORDER ====================
    private void BuildGuestsAndControllersView()
    {
        PanelGuestsAndControllers.Children.Clear();
        bool fr = _settings.IsFrench;
        var guests = _session.Guests;

        if (guests.Count == 0)
        {
            PanelGuestsAndControllers.Children.Add(CreateEmptyStateCard(
                fr ? "Aucun invité connecté pour l'instant" : "No Guests Connected Yet",
                fr
                    ? "Invitez un ami ou partagez un Lien Invité / QR Code. Dès qu'un joueur rejoint, ses contrôles Clavier, Souris, Manette et son numéro de Joueur apparaissent ici en temps réel."
                    : "Invite a friend or share a Guest Link / QR Code. As soon as someone joins, their Keyboard, Mouse, Controller switches and Player slot appear here live."));
            return;
        }

        // 1. Global Master Controls Bar
        var masterCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1D, 0x35)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x45, 0x78)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(13, 10, 13, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var masterStack = new StackPanel();
        var masterTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        masterTop.Children.Add(new TextBlock
        {
            Text = fr ? $"CONTRÔLE GLOBAL ({guests.Count} connectés)" : $"MASTER CONTROLS ({guests.Count} connected)",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center
        });

        var btnPauseAll = new Button
        {
            Content = _session.AllGuestsMuted
                ? (fr ? "Rendre Contrôles (Ctrl+Alt+G)" : "Restore Controls (Ctrl+Alt+G)")
                : (fr ? "Pause Hôte (Ctrl+Alt+D)" : "Host Pause (Ctrl+Alt+D)"),
            Style = (Style)FindResource(_session.AllGuestsMuted ? "NeonPrimaryButton" : "NeonDangerButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(btnPauseAll, Dock.Right);
        btnPauseAll.Click += (_, _) =>
        {
            if (_session.AllGuestsMuted) _session.GiveBackControl();
            else _session.TakeAllControl();
        };
        masterTop.Children.Add(btnPauseAll);
        masterStack.Children.Add(masterTop);

        var masterToggles = new UniformGrid { Columns = 3 };
        masterToggles.Children.Add(CreateMasterPeripheralToggle(fr ? "Tous Claviers" : "All Keyboards", guests.All(g => g.KeyboardEnabled), 0));
        masterToggles.Children.Add(CreateMasterPeripheralToggle(fr ? "Toutes Souris" : "All Mice", guests.All(g => g.MouseEnabled), 1));
        masterToggles.Children.Add(CreateMasterPeripheralToggle(fr ? "Toutes Manettes" : "All Gamepads", guests.All(g => g.ControllerEnabled), 2));
        masterStack.Children.Add(masterToggles);
        masterCard.Child = masterStack;
        PanelGuestsAndControllers.Children.Add(masterCard);

        // 2. Individual Guest Cards
        foreach (var g in guests)
        {
            PanelGuestsAndControllers.Children.Add(CreateGuestControlCard(g));
        }

        // 3. Controller Slot Order Matrix
        if (_bridge.Controllers.CanMove)
        {
            PanelGuestsAndControllers.Children.Add(CreateSectionHeader(
                fr ? "ORDRE DES MANETTES (JOUEUR 1 À JOUEUR 4+)" : "CONTROLLER SLOT ORDER (PLAYER 1 TO PLAYER 4+)"));

            var slots = _session.GetControllerSlots();
            int maxSlotToShow = Math.Max(4, slots.Count > 0 ? slots.Max(s => s.SlotIndex) + 1 : 4);
            maxSlotToShow = Math.Min(20, maxSlotToShow);

            for (int s = 0; s < maxSlotToShow; s++)
            {
                var matched = slots.FirstOrDefault(x => x.SlotIndex == s);
                bool inUse = matched != null || _session.IsControllerSlotInUse(s);
                if (s >= 4 && !inUse) continue;

                PanelGuestsAndControllers.Children.Add(CreateControllerSlotRow(s, matched, inUse, maxSlotToShow));
            }
        }
    }

    private UIElement CreateMasterPeripheralToggle(string label, bool isChecked, int which)
    {
        var tb = new ToggleButton
        {
            Content = label,
            IsChecked = isChecked,
            Style = (Style)FindResource("NeonPillToggle"),
            Margin = new Thickness(2)
        };
        tb.Click += (_, _) => _session.SetAllGuestsPeripheral(which, tb.IsChecked == true);
        return tb;
    }

    private UIElement CreateGuestControlCard(ConnectedGuestInfo g)
    {
        bool fr = _settings.IsFrench;
        var card = new Border
        {
            Background = (Brush)FindResource("BrushCard"),
            BorderBrush = (Brush)FindResource("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };

        var btnKick = new Button
        {
            Content = fr ? "Expulser" : "Remove",
            Style = (Style)FindResource("NeonDangerButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        ulong keyCapture = g.Key;
        btnKick.Click += (_, _) => _session.KickGuest(keyCapture);
        DockPanel.SetDock(btnKick, Dock.Right);
        topRow.Children.Add(btnKick);

        string devTag = g.FormFactor switch
        {
            ESteamDeviceFormFactor.Phone => "Mobile",
            ESteamDeviceFormFactor.Tablet => fr ? "Tablette" : "Tablet",
            ESteamDeviceFormFactor.TV => "TV",
            ESteamDeviceFormFactor.Computer => "PC",
            _ => ""
        };

        var mins = Math.Max(0, (int)(DateTimeOffset.Now - g.JoinedAt).TotalMinutes);
        string timeText = mins == 0
            ? (fr ? "À l'instant" : "Just joined")
            : (fr ? $"Depuis {mins} min" : $"{mins} min");
        string resText = g.Resolution.Width > 0 ? $" · {g.Resolution.Width}×{g.Resolution.Height}" : "";
        string devPrefix = string.IsNullOrEmpty(devTag) ? "" : $"{devTag} · ";

        var infoStack = new StackPanel();
        infoStack.Children.Add(new TextBlock
        {
            Text = _session.GetGuestDisplayName(g),
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = $"{devPrefix}{timeText}{resText} · Session #{g.SessionId}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
        });
        topRow.Children.Add(infoStack);
        stack.Children.Add(topRow);

        var switchesGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 7) };
        var tgKbd = new ToggleButton { Content = fr ? "Clavier" : "Keyboard", IsChecked = g.KeyboardEnabled, Style = (Style)FindResource("NeonPillToggle"), Margin = new Thickness(0, 0, 4, 0) };
        var tgMouse = new ToggleButton { Content = fr ? "Souris" : "Mouse", IsChecked = g.MouseEnabled, Style = (Style)FindResource("NeonPillToggle"), Margin = new Thickness(2, 0, 2, 0) };
        var tgCtrl = new ToggleButton { Content = fr ? "Manette" : "Gamepad", IsChecked = g.ControllerEnabled, Style = (Style)FindResource("NeonPillToggle"), Margin = new Thickness(4, 0, 0, 0) };

        void PushPerms() => _session.SetGuestPermissions(keyCapture, tgKbd.IsChecked == true, tgMouse.IsChecked == true, tgCtrl.IsChecked == true);
        tgKbd.Click += (_, _) => PushPerms();
        tgMouse.Click += (_, _) => PushPerms();
        tgCtrl.Click += (_, _) => PushPerms();

        switchesGrid.Children.Add(tgKbd);
        switchesGrid.Children.Add(tgMouse);
        switchesGrid.Children.Add(tgCtrl);
        stack.Children.Add(switchesGrid);

        var presetsWrap = new WrapPanel();
        presetsWrap.Children.Add(CreatePresetChip(fr ? "Accès Total" : "Full Access", () => _session.SetGuestPermissions(keyCapture, true, true, true)));
        presetsWrap.Children.Add(CreatePresetChip(fr ? "Manette seule" : "Gamepad Only", () => _session.SetGuestPermissions(keyCapture, false, false, true)));
        presetsWrap.Children.Add(CreatePresetChip(fr ? "Clavier + Souris" : "Kbd + Mouse", () => _session.SetGuestPermissions(keyCapture, true, true, false)));
        presetsWrap.Children.Add(CreatePresetChip(fr ? "Spectateur" : "Watch Only", () => _session.SetGuestPermissions(keyCapture, false, false, false)));
        stack.Children.Add(presetsWrap);

        card.Child = stack;
        return card;
    }

    private UIElement CreatePresetChip(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Style = (Style)FindResource("NeonSecondaryButton"),
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 10.5,
            Margin = new Thickness(0, 0, 5, 0)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private UIElement CreateControllerSlotRow(int slotIndex, ControllerSlotEntry? entry, bool inUse, int totalShown)
    {
        bool fr = _settings.IsFrench;
        var row = new Border
        {
            Background = new SolidColorBrush(inUse ? Color.FromRgb(0x13, 0x20, 0x38) : Color.FromRgb(0x0E, 0x15, 0x26)),
            BorderBrush = new SolidColorBrush(inUse ? Color.FromRgb(0x27, 0x45, 0x75) : Color.FromRgb(0x1B, 0x27, 0x42)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 0, 0, 5)
        };

        var dock = new DockPanel();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        var btnRumble = new Button
        {
            Content = fr ? "Vibrer" : "Rumble",
            Style = (Style)FindResource("NeonSecondaryButton"),
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11,
            IsEnabled = inUse,
            Margin = new Thickness(0, 0, 5, 0)
        };
        int sCapture = slotIndex;
        btnRumble.Click += (_, _) => _session.RumbleControllerSlot(sCapture);
        actions.Children.Add(btnRumble);

        var btnUp = new Button
        {
            Content = "▲",
            Style = (Style)FindResource("NeonSecondaryButton"),
            Padding = new Thickness(7, 3, 7, 3),
            FontSize = 10.5,
            IsEnabled = slotIndex > 0 && inUse,
            Margin = new Thickness(0, 0, 4, 0)
        };
        btnUp.Click += (_, _) => _session.SwapControllerSlots(sCapture, sCapture - 1);
        actions.Children.Add(btnUp);

        var btnDown = new Button
        {
            Content = "▼",
            Style = (Style)FindResource("NeonSecondaryButton"),
            Padding = new Thickness(7, 3, 7, 3),
            FontSize = 10.5,
            IsEnabled = slotIndex + 1 < totalShown && inUse
        };
        btnDown.Click += (_, _) => _session.SwapControllerSlots(sCapture, sCapture + 1);
        actions.Children.Add(btnDown);

        dock.Children.Add(actions);

        var badge = new Border
        {
            Width = 34,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(inUse ? Color.FromRgb(0x00, 0xB8, 0xD9) : Color.FromRgb(0x1E, 0x29, 0x3B)),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock
            {
                Text = fr ? $"J{slotIndex + 1}" : $"P{slotIndex + 1}",
                FontWeight = FontWeights.ExtraBold,
                FontSize = 12,
                Foreground = new SolidColorBrush(inUse ? Color.FromRgb(0x06, 0x0B, 0x14) : Color.FromRgb(0x64, 0x74, 0x8B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        DockPanel.SetDock(badge, Dock.Left);
        dock.Children.Add(badge);

        string ownerText;
        if (!inUse)
        {
            ownerText = fr ? "Emplacement libre" : "Empty slot";
        }
        else if (entry != null)
        {
            bool isHost = entry.Player.GuestID == 0 &&
                          (entry.Player.PlayerID.Value == 0 || entry.Player.PlayerID == _bridge.GetMySteamID());
            string who = isHost
                ? (fr ? "Vous (Hôte)" : "You (Host)")
                : ResolveControllerOwnerName(entry.Player, fr);
            ownerText = $"{who} · {SteamResultMessages.ControllerTypeName(entry.ControllerType, fr)}";
        }
        else
        {
            ownerText = fr ? "Manette active détectée" : "Active controller";
        }

        dock.Children.Add(new TextBlock
        {
            Text = ownerText,
            FontSize = 12.5,
            FontWeight = inUse ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(inUse ? Color.FromRgb(0xF8, 0xFA, 0xFC) : Color.FromRgb(0x64, 0x74, 0x8B)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        row.Child = dock;
        return row;
    }

    private string ResolveControllerOwnerName(RemotePlayPlayer_t p, bool fr)
    {
        ulong key = RemotePlaySessionManager.ComputeGuestKey(p);
        var g = _session.Guests.FirstOrDefault(x => x.Key == key || (p.GuestID != 0 && x.Player.GuestID == p.GuestID));
        if (g != null) return _session.GetGuestDisplayName(g);
        if (p.PlayerID.IsValidIndividual) return _bridge.GetFriendPersonaName(p.PlayerID);
        return fr ? $"Invité #{p.GuestID}" : $"Guest #{p.GuestID}";
    }

    // ==================== TAB 3: QUICK LAUNCHER ====================
    private void BuildLauncherView()
    {
        PanelLauncherContent.Children.Clear();
        bool fr = _settings.IsFrench;

        var extHeader = new DockPanel { Margin = new Thickness(2, 4, 0, 8) };
        var btnAddExe = new Button
        {
            Content = fr ? "+ Lancer un .EXE hors-Steam" : "+ Run Non-Steam .EXE",
            Style = (Style)FindResource("NeonPrimaryButton"),
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.5,
            IsEnabled = _bridge.IsInitialized && _bridge.Shortcuts.CanAddTemporary
        };
        btnAddExe.Click += OnLaunchExeDialogClick;
        DockPanel.SetDock(btnAddExe, Dock.Right);
        extHeader.Children.Add(btnAddExe);
        extHeader.Children.Add(new TextBlock
        {
            Text = fr ? "PROGRAMMES & ÉMULATEURS HORS-STEAM" : "EXTERNAL .EXE & EMULATORS",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center
        });
        PanelLauncherContent.Children.Add(extHeader);

        if (_settings.Data.ExternalPrograms.Count == 0)
        {
            PanelLauncherContent.Children.Add(new Border
            {
                Background = (Brush)FindResource("BrushCard"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new TextBlock
                {
                    Text = fr
                        ? "Lancez n'importe quel fichier .exe (émulateur, jeu indépendant, etc.) via Steam en 1 clic pour transmettre le son et les manettes sans l'ajouter définitivement à Steam."
                        : "Launch any .exe (emulator, indie game, etc.) through Steam in 1 click so guests get full audio and gamepad support without adding it permanently to Steam.",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        else
        {
            foreach (var prog in _settings.Data.ExternalPrograms.ToList())
            {
                var card = new Border
                {
                    Background = (Brush)FindResource("BrushCard"),
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var dock = new DockPanel();
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(btns, Dock.Right);

                var btnPlay = new Button
                {
                    Content = fr ? "Lancer" : "Play",
                    Style = (Style)FindResource("NeonSecondaryButton"),
                    Padding = new Thickness(12, 5, 12, 5),
                    Margin = new Thickness(0, 0, 5, 0),
                    IsEnabled = _bridge.IsInitialized && _bridge.Shortcuts.CanAddTemporary
                };
                var progCapture = prog;
                btnPlay.Click += (_, _) =>
                {
                    if (!_session.LaunchExternalProgram(progCapture, out string err))
                        ShowInlineBanner(fr ? "Impossible de lancer" : "Launch error", err, isError: true);
                };
                btns.Children.Add(btnPlay);

                var btnDel = new Button
                {
                    Content = "✕",
                    Style = (Style)FindResource("TitleBarButton"),
                    Width = 26,
                    Height = 26
                };
                btnDel.Click += (_, _) =>
                {
                    _settings.RemoveExternalProgram(progCapture);
                    BuildLauncherView();
                };
                btns.Children.Add(btnDel);
                dock.Children.Add(btns);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = prog.Name, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
                info.Children.Add(new TextBlock { Text = prog.ExePath, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)), TextTrimming = TextTrimming.CharacterEllipsis });
                dock.Children.Add(info);
                card.Child = dock;
                PanelLauncherContent.Children.Add(card);
            }
        }

        PanelLauncherContent.Children.Add(CreateSectionHeader(
            fr ? "BIBLIOTHÈQUE STEAM & RACCOURCIS INSTALLÉS" : "INSTALLED STEAM GAMES & SHORTCUTS"));

        if (!_bridge.IsInitialized)
        {
            PanelLauncherContent.Children.Add(new TextBlock
            {
                Text = fr ? "Connectez Steam pour charger votre bibliothèque." : "Connect Steam to load your library.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                FontSize = 12,
                Margin = new Thickness(4)
            });
            return;
        }

        var recents = SteamLibraryScanner.GetRecentGames(_bridge.SteamDirectory, _bridge.GetMySteamID().AccountId, maxCount: 24);
        if (recents.Count == 0)
        {
            PanelLauncherContent.Children.Add(new TextBlock
            {
                Text = fr ? "Aucun jeu installé trouvé dans vos bibliothèques Steam." : "No installed games found in your Steam library folders.",
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                FontSize = 12,
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (var g in recents)
        {
            var card = new Border
            {
                Background = (Brush)FindResource("BrushCard"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var dock = new DockPanel();

            var btnPlay = new Button
            {
                Content = fr ? "Jouer" : "Play",
                Style = (Style)FindResource("NeonSecondaryButton"),
                Padding = new Thickness(14, 6, 14, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            ulong gid64 = g.GameId.Value;
            btnPlay.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo($"steam://rungameid/{gid64}") { UseShellExecute = true });
                }
                catch { }
            };
            DockPanel.SetDock(btnPlay, Dock.Right);
            dock.Children.Add(btnPlay);

            var thumb = new Border
            {
                Width = 92,
                Height = 42,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x15, 0x26)),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 11, 0)
            };
            if (!string.IsNullOrEmpty(g.BannerPath) && File.Exists(g.BannerPath))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 184;
                    bi.UriSource = new Uri(g.BannerPath);
                    bi.EndInit();
                    bi.Freeze();
                    thumb.Child = new Image { Source = bi, Stretch = Stretch.UniformToFill };
                }
                catch { }
            }
            DockPanel.SetDock(thumb, Dock.Left);
            dock.Children.Add(thumb);

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock
            {
                Text = g.Name,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            txt.Children.Add(new TextBlock
            {
                Text = g.IsNonSteamShortcut ? (fr ? "Raccourci Non-Steam" : "Non-Steam Shortcut") : $"Steam · AppID {g.GameId.AppId}",
                FontSize = 11,
                Foreground = new SolidColorBrush(g.IsNonSteamShortcut ? Color.FromRgb(0x8B, 0x5C, 0xF6) : Color.FromRgb(0x00, 0xE5, 0xFF))
            });
            dock.Children.Add(txt);

            card.Child = dock;
            PanelLauncherContent.Children.Add(card);
        }
    }

    // ==================== UI HELPERS & EVENTS ====================
    private static TextBlock CreateSectionHeader(string title) => new()
    {
        Text = title,
        FontSize = 10.5,
        FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
        Margin = new Thickness(2, 8, 0, 6)
    };

    private static Border CreateEmptyStateCard(string title, string subtitle)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(22, 20, 22, 20) };
        stack.Children.Add(new Border
        {
            Width = 36,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        });
        stack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) });
        stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x18, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x2E, 0x4D)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 8, 0, 8),
            Child = stack
        };
    }

    private void HandleNewGuestLinkReady(string url, uint slot)
    {
        bool fr = _settings.IsFrench;
        CopyLinkToClipboard(url);

        ShowInlineBanner(
            fr ? $"Lien Invité #{slot} créé et copié" : $"Guest Link #{slot} created and copied",
            url,
            isError: false);

        if (_openQrOnNextGuestLink)
        {
            _openQrOnNextGuestLink = false;
            OpenQrModal(url, 0, slot);
        }
    }

    private void HandleGuestJoinOrLeave(ConnectedGuestInfo guest, bool joined)
    {
        bool fr = _settings.IsFrench;
        string gName = _session.GetGuestDisplayName(guest);

        if (_settings.Data.SoundEffectsEnabled)
        {
            if (joined) SoundFxService.PlayGuestJoined();
            else SoundFxService.PlayGuestLeft();
        }

        string title = joined
            ? (fr ? $"{gName} a rejoint la partie" : $"{gName} joined the session")
            : (fr ? $"{gName} a quitté la partie" : $"{gName} left the session");

        string sub = joined
            ? (fr ? $"Clavier : {(guest.KeyboardEnabled ? "ON" : "OFF")} · Souris : {(guest.MouseEnabled ? "ON" : "OFF")} · Manette : {(guest.ControllerEnabled ? "ON" : "OFF")}" : $"Kbd: {(guest.KeyboardEnabled ? "ON" : "OFF")} · Mouse: {(guest.MouseEnabled ? "ON" : "OFF")} · Pad: {(guest.ControllerEnabled ? "ON" : "OFF")}")
            : (fr ? $"{_session.Guests.Count} invité(s) restant(s)" : $"{_session.Guests.Count} guest(s) remaining");

        ShowInlineBanner(title, sub, isError: false);
        TriggerHudToast(title, sub, joined ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B));

        if (joined && _settings.Data.AutoFocusGameOnJoin && IsActive)
        {
            Win32Interop.BringGameWindowToFront();
        }
    }

    private void TriggerHudToast(string title, string subtitle, Color color)
    {
        if (!_settings.Data.InGameHudNotifications) return;
        _hudToast.ShowToast(title, subtitle, color, _settings.Data.PrivacyShieldEnabled, $"{FullAppBrandName.ToUpperInvariant()} · HUD");
    }

    private void ShowInlineBanner(string title, string detail, bool isError)
    {
        TxtBannerTitle.Text = title;
        TxtBannerDetail.Text = detail;
        InlineBanner.BorderBrush = new SolidColorBrush(isError ? Color.FromRgb(0xEF, 0x44, 0x44) : Color.FromRgb(0x00, 0xE5, 0xFF));
        InlineBanner.Background = new SolidColorBrush(isError ? Color.FromRgb(0x2B, 0x11, 0x1A) : Color.FromRgb(0x11, 0x22, 0x3D));
        InlineBanner.Visibility = Visibility.Visible;
        _bannerTimer.Stop();
        _bannerTimer.Start();
    }

    private void CopyLinkToClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayLinkCopied();
        }
        catch { }
    }

    private void OpenQrModal(string url, ulong friendId, uint guestId)
    {
        var modal = new QrCodeModalWindow(
            url,
            _settings.IsFrench,
            _settings.Data.PrivacyShieldEnabled,
            () => _session.GetWaitingInvites().Any(w => w.FriendSteamId == friendId && w.GuestId == guestId))
        {
            Owner = IsVisible ? this : null
        };
        modal.ShowDialog();
    }

    // ==================== BUTTON HANDLERS ====================
    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) OnMaximizeClick(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnCreateGuestLinkClick(object sender, RoutedEventArgs e)
    {
        _session.CreateGuestInviteLink();
    }

    private void OnShowQrClick(object sender, RoutedEventArgs e)
    {
        string existing = _session.GetLatestActiveGuestLink();
        if (!string.IsNullOrEmpty(existing))
        {
            var match = _session.GetWaitingInvites().LastOrDefault(w => w.FriendSteamId == 0 && w.Url == existing);
            OpenQrModal(existing, 0, match?.GuestId ?? 0);
        }
        else
        {
            _openQrOnNextGuestLink = true;
            _session.CreateGuestInviteLink();
        }
    }

    private void OnLaunchExeDialogClick(object sender, RoutedEventArgs e)
    {
        var dlg = new ExternalProgramDialog(_settings.IsFrench, _settings.Data.PrivacyShieldEnabled)
        {
            Owner = this
        };
        if (dlg.ShowDialog() == true && dlg.ResultEntry != null)
        {
            if (!_session.LaunchExternalProgram(dlg.ResultEntry, out string err))
            {
                ShowInlineBanner(_settings.IsFrench ? "Erreur de lancement" : "Launch failed", err, isError: true);
            }
        }
    }

    private void OnToggleScreenShareClick(object sender, RoutedEventArgs e)
    {
        if (_session.IsScreenShareActive || _session.IsScreenShareStarting)
        {
            _session.StopScreenShare();
        }
        else
        {
            if (!_session.StartScreenShare(out string err))
            {
                ShowInlineBanner(_settings.IsFrench ? "Erreur Partage d'Écran" : "Screen Share Error", err, isError: true);
            }
        }
    }

    private void OnEndSessionClick(object sender, RoutedEventArgs e)
    {
        if (_session.IsScreenShareActive || _session.IsScreenShareStarting)
            _session.StopScreenShare();
        else
            _session.EndSession();
    }

    private void OnDismissBannerClick(object sender, RoutedEventArgs e) =>
        InlineBanner.Visibility = Visibility.Collapsed;

    private void OnNavTabChanged(object sender, RoutedEventArgs e)
    {
        if (ViewFriends == null) return;
        ViewFriends.Visibility = TabFriends.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ViewGuests.Visibility = TabGuests.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ViewLauncher.Visibility = TabLauncher.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ViewEngine.Visibility = TabEngine.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(BoxFriendSearch.Text);
        TxtSearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        BuildFriendsListView();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        BoxFriendSearch.Text = "";
        BoxFriendSearch.Focus();
    }

    private void OnToggleShieldClick(object sender, RoutedEventArgs e)
    {
        _settings.Data.PrivacyShieldEnabled = !_settings.Data.PrivacyShieldEnabled;
        _settings.Save();
        ChkPrivacyShield.IsChecked = _settings.Data.PrivacyShieldEnabled;
        ApplyCaptureShieldNow();
    }

    private void OnToggleLanguageClick(object sender, RoutedEventArgs e)
    {
        _settings.Data.Language = _settings.IsFrench ? "en" : "fr";
        _settings.Save();
        ApplyLocalization();
        RefreshAllViews();
    }

    private void OnToggleTopmostClick(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        _settings.Data.AlwaysOnTop = Topmost;
        _settings.Save();
        UpdateHeaderShieldBadge();
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        _settings.Data.PrivacyShieldEnabled = ChkPrivacyShield.IsChecked == true;
        _settings.Data.InGameHudNotifications = ChkHudOverlay.IsChecked == true;
        _settings.Data.SoundEffectsEnabled = ChkSoundFx.IsChecked == true;
        _settings.Data.AutoFocusGameOnJoin = ChkAutoFocusGame.IsChecked == true;
        _settings.Save();
        ApplyCaptureShieldNow();
    }

    private void ApplyCaptureShieldNow()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyWindowCaptureShield(hwnd, _settings.Data.PrivacyShieldEnabled);
        UpdateHeaderShieldBadge();
    }

    private void OnStartWindowsToggled(object sender, RoutedEventArgs e) =>
        AppSettingsService.SetStartWithWindows(ChkStartWindows.IsChecked == true);

    private void OnApplyBrandingClick(object sender, RoutedEventArgs e)
    {
        string newTitle = BoxCustomTitle.Text.Trim();
        if (string.IsNullOrEmpty(newTitle))
        {
            newTitle = "NEON";
            BoxCustomTitle.Text = newTitle;
        }
        _settings.Data.CustomAppTitle = newTitle;
        _settings.Data.CustomAppBadge = BoxCustomBadge.Text.Trim();
        _settings.Save();
        ApplyCustomBranding();

        bool fr = _settings.IsFrench;
        ShowInlineBanner(
            fr ? $"Application renommée en « {FullAppBrandName} »" : $"App renamed to \"{FullAppBrandName}\"",
            fr ? "Le titre, le badge, la barre système et le HUD ont été mis à jour." : "Header, badge, system tray, and in-game HUD updated.",
            isError: false);
    }

    private void OnTestHudClick(object sender, RoutedEventArgs e)
    {
        bool fr = _settings.IsFrench;
        if (_settings.Data.SoundEffectsEnabled) SoundFxService.PlayGuestJoined();
        _hudToast.ShowToast(
            fr ? "Joueur 2 (DualSense PS5) connecté" : "Player 2 (DualSense PS5) joined",
            fr ? "Aperçu de l'Overlay Gaming HUD en jeu" : "In-Game Gaming HUD Overlay preview",
            Color.FromRgb(0x00, 0xE5, 0xFF),
            _settings.Data.PrivacyShieldEnabled,
            $"{FullAppBrandName.ToUpperInvariant()} · HUD");
    }

    private void OnCopyLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(BoxDiagnosticLogs.Text);
            BtnCopyLogs.Content = _settings.IsFrench ? "Copié" : "Copied";
        }
        catch { }
    }

    // ==================== SYSTEM TRAY & WINDOW LIFECYCLE ====================
    private void InitializeTrayIcon()
    {
        try
        {
            System.Drawing.Icon? icon = null;
            string exePath = Environment.ProcessPath ?? "";
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon ?? System.Drawing.SystemIcons.Application,
                Text = "Neon Play",
                Visible = true
            };

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Ouvrir Neon Play", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
            menu.Items.Add("Créer Lien Invité / Guest Link", null, (_, _) => Dispatcher.Invoke(() =>
            {
                _session.CreateGuestInviteLink();
            }));
            menu.Items.Add("Arrêter Session / End Session", null, (_, _) => Dispatcher.Invoke(() => _session.EndSession()));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quitter / Exit", null, (_, _) => Dispatcher.Invoke(RequestExplicitExit));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        }
        catch { }
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) =>
        RequestExplicitExit();

    private void RequestExplicitExit()
    {
        _explicitExitRequested = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_explicitExitRequested && _session.IsSessionActive)
        {
            e.Cancel = true;
            Hide();
            TriggerHudToast(
                _settings.IsFrench ? "Neon Play réduit dans la barre système" : "Neon Play minimized to tray",
                _settings.IsFrench ? "La session Remote Play continue en arrière-plan." : "Your Remote Play session stays active.",
                Color.FromRgb(0x00, 0xE5, 0xFF));
            return;
        }

        _mainTimer.Stop();
        UnregisterGlobalHotkeys();
        _session.StopScreenShare(appClosing: true);
        _bridge.Dispose();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _hudToast.Close();
        base.OnClosing(e);
    }
}
