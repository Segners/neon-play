using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace NeonPlay.Services;

public sealed record ExternalProgramEntry(
    string Name,
    string ExePath,
    string LaunchArguments,
    long LastLaunchedUnix);

public sealed record FriendPermissionMemory(
    bool Keyboard,
    bool Mouse,
    bool Controller);

public sealed class AppSettingsData
{
    public string CustomAppTitle { get; set; } = "NEON";
    public string CustomAppBadge { get; set; } = "PLAY";
    public string Language { get; set; } = "fr";
    public bool PrivacyShieldEnabled { get; set; } = true;
    public bool InGameHudNotifications { get; set; } = true;
    public bool SoundEffectsEnabled { get; set; } = true;
    public bool AutoFocusGameOnJoin { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public HashSet<ulong> PinnedFriends { get; set; } = new();
    public Dictionary<ulong, FriendPermissionMemory> FriendPermissions { get; set; } = new();
    public Dictionary<ulong, long> RecentCoplayUnix { get; set; } = new();
    public List<ExternalProgramEntry> ExternalPrograms { get; set; } = new();
    public Dictionary<uint, string> CachedSteamAppNames { get; set; } = new();
}

public sealed class AppSettingsService
{
    private readonly string _settingsFilePath;
    public AppSettingsData Data { get; private set; } = new();

    public bool IsFrench => !string.Equals(Data.Language, "en", StringComparison.OrdinalIgnoreCase);

    public AppSettingsService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string folder = Path.Combine(appData, "NeonPlay");
        Directory.CreateDirectory(folder);
        _settingsFilePath = Path.Combine(folder, "settings.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettingsData>(json);
                if (loaded != null)
                {
                    // Auto-migrate previous default branding ("REMOTE PLAY" + "ULTRA") to "NEON" + "PLAY"
                    if (string.Equals(loaded.CustomAppTitle, "REMOTE PLAY", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(loaded.CustomAppBadge, "ULTRA", StringComparison.OrdinalIgnoreCase))
                    {
                        loaded.CustomAppTitle = "NEON";
                        loaded.CustomAppBadge = "PLAY";
                    }
                    Data = loaded;
                }
            }
        }
        catch
        {
            Data = new AppSettingsData();
        }
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFilePath, json);
        }
        catch { }
    }

    public bool IsFriendPinned(ulong steamId) => Data.PinnedFriends.Contains(steamId);

    public void TogglePinFriend(ulong steamId)
    {
        if (!Data.PinnedFriends.Remove(steamId))
            Data.PinnedFriends.Add(steamId);
        Save();
    }

    public (bool Kbd, bool Mouse, bool Ctrl) GetSavedFriendPermissions(ulong steamId)
    {
        if (steamId != 0 && Data.FriendPermissions.TryGetValue(steamId, out var mem))
            return (mem.Keyboard, mem.Mouse, mem.Controller);
        return (true, true, true);
    }

    public void SaveFriendPermissions(ulong steamId, bool kbd, bool mouse, bool ctrl)
    {
        if (steamId == 0) return;
        Data.FriendPermissions[steamId] = new FriendPermissionMemory(kbd, mouse, ctrl);
        Save();
    }

    public void RecordRecentCoplay(ulong steamId)
    {
        if (steamId == 0) return;
        Data.RecentCoplayUnix[steamId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Save();
    }

    public void RememberExternalProgram(ExternalProgramEntry entry)
    {
        Data.ExternalPrograms.RemoveAll(p =>
            string.Equals(p.ExePath, entry.ExePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.LaunchArguments, entry.LaunchArguments, StringComparison.Ordinal));
        Data.ExternalPrograms.Insert(0, entry);
        if (Data.ExternalPrograms.Count > 10)
            Data.ExternalPrograms.RemoveRange(10, Data.ExternalPrograms.Count - 10);
        Save();
    }

    public void RemoveExternalProgram(ExternalProgramEntry entry)
    {
        Data.ExternalPrograms.RemoveAll(p =>
            string.Equals(p.ExePath, entry.ExePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.LaunchArguments, entry.LaunchArguments, StringComparison.Ordinal));
        Save();
    }

    public static bool GetStartWithWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            return key?.GetValue("NeonPlay") is string s && !string.IsNullOrEmpty(s);
        }
        catch { return false; }
    }

    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? "";
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue("NeonPlay", $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue("NeonPlay", false);
            }
        }
        catch { }
    }
}
