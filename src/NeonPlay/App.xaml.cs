using System.IO;
using System.Text;
using System.Windows;
using NeonPlay.Core;
using NeonPlay.Services;
using NeonPlay.UI;

namespace NeonPlay;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeupEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string[] args = e.Args;

        // 1. Headless temporary shortcut stand-in mode for "Share My Screen"
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--share-screen" && i + 1 < args.Length)
            {
                int code = Win32Interop.RunScreenSharePlaceholder(args[i + 1]);
                Environment.Exit(code);
                return;
            }
        }

        // 2. Automated binary self-test / diagnostic probe mode
        int probeIdx = Array.IndexOf(args, "--headless-probe");
        if (probeIdx >= 0)
        {
            string? outPath = null;
            int outIdx = Array.IndexOf(args, "--probe-out");
            if (outIdx >= 0 && outIdx + 1 < args.Length)
                outPath = args[outIdx + 1];

            RunHeadlessProbe(outPath);
            Environment.Exit(0);
            return;
        }

        // 3. Single-instance guard with existing window wakeup
        const string mutexName = @"Local\NeonPlay_SingleInstance_Mutex";
        const string eventName = @"Local\NeonPlay_SingleInstance_Wakeup";

        _singleInstanceMutex = new Mutex(true, mutexName, out bool createdNew);
        _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);

        if (!createdNew)
        {
            _wakeupEvent.Set();
            Environment.Exit(0);
            return;
        }

        bool startMinimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        uint forcedAppId = 0;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if ((args[i] == "-a" || args[i] == "--appid") && uint.TryParse(args[i + 1], out uint parsed))
                forcedAppId = parsed;
        }

        var mainWin = new MainWindow(startMinimized, forcedAppId);
        MainWindow = mainWin;

        // Background listener to restore window when a second instance is opened
        Task.Run(() =>
        {
            while (true)
            {
                if (_wakeupEvent.WaitOne())
                {
                    Dispatcher.Invoke(() => mainWin.RestoreFromTray());
                }
            }
        });

        if (!startMinimized)
        {
            mainWin.Show();
        }
    }

    private static void RunHeadlessProbe(string? outPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Neon Play - Self-Healing Steam Engine Probe ===");
        using var bridge = new SteamClientBridge();
        bool dllLoaded = bridge.LoadDllAndDiscoverSlots(out var slots);
        sb.AppendLine($"SteamDirectory: {bridge.SteamDirectory}");
        sb.AppendLine($"DllLoaded: {dllLoaded}");
        foreach (var kv in slots)
        {
            sb.AppendLine($"SteamUI_DiscoveredSlot: {kv.Key} => #{kv.Value}");
        }

        bool fullInit = bridge.TryInitialize();
        sb.AppendLine($"LiveSteamClientInit: {fullInit} (Status={bridge.Status})");
        if (!fullInit)
        {
            // Offline binary verification of Layer-2 VTable scanner directly against steamclient64.dll!
            if (bridge.ProbeOfflineVTables(slots, out string offlineReport))
                sb.AppendLine(offlineReport);
        }
        if (fullInit)
        {
            sb.AppendLine($"SignedInUser: {bridge.GetMyPersonaName()} ({bridge.GetMySteamID().Value})");
            sb.AppendLine($"RemoteManager_MethodsResolved: {bridge.RemoteManager.VTable.Methods.Count}");
            foreach (string keyMethod in new[]
            {
                "BCreateRemotePlayInviteAndSession",
                "CancelRemotePlayInviteAndSession",
                "BCreateRemotePlayGroup",
                "GetLocalRemotePlayTogetherGroupID",
                "GetRemotePlayTogetherGroupIDForOverlayPID",
                "GetAvailableRemotePlayTogetherGuestID",
                "SetPerUserKeyboardInputEnabled",
                "SetPerUserMouseInputEnabled",
                "SetPerUserControllerInputEnabled",
                "SetStreamingDesktopToRemotePlayTogetherEnabled"
            })
            {
                sb.AppendLine($"  Method[{keyMethod}]: slot={bridge.RemoteManager.VTable.IndexOf(keyMethod)}");
            }
            sb.AppendLine($"Shortcuts_CanAddTemporary: {bridge.Shortcuts.CanAddTemporary} ({bridge.Shortcuts.VTable.Methods.Count} methods)");
            sb.AppendLine($"Controllers_CanMove: {bridge.Controllers.CanMove} ({bridge.Controllers.VTable.Methods.Count} methods)");
            var running = bridge.GetRunningGameID();
            sb.AppendLine($"RunningGameID: {running.Value} (Valid={running.IsValid})");
        }

        var qrBmp = QrCodeGenerator.RenderBitmap("https://s.team/remoteplay/connect/ULTRA-TEST-998877", 8, 4);
        sb.AppendLine($"QrGeneratorSelfTest: OK ({qrBmp.PixelWidth}x{qrBmp.PixelHeight}px)");
        if (!string.IsNullOrEmpty(outPath))
        {
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            QrCodeGenerator.SavePng(qrBmp, outPath + ".qr.png");
            return;
        }
        Console.WriteLine(sb.ToString());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.Dispose();
        _wakeupEvent?.Dispose();
        base.OnExit(e);
    }
}
