using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NeonPlay.Services;

namespace NeonPlay.Core;

public sealed record RecentSteamGame(
    CGameID GameId,
    string Name,
    long LastPlayedUnix,
    bool IsNonSteamShortcut,
    string? BannerPath);

public static class SteamLibraryScanner
{
    private static readonly Regex s_pathRegex = new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex s_nameRegex = new("\"name\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);

    private static readonly Dictionary<uint, string> s_appNameCache = new();
    private static readonly ConcurrentDictionary<uint, long> s_storeLookupAttemptMs = new();
    private static readonly HttpClient s_httpClient = CreateHttpClient();
    private static long s_lastRegPollTick;
    private static uint s_cachedRegApp;

    public static event Action<uint, string>? OnStoreAppNameResolved;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) SteamOverlay");
        return client;
    }

    /// <summary>
    /// Multi-tier Steam Game Name Resolver:
    /// 1) In-memory + settings.json persistent cache
    /// 2) Local installed appmanifest_*.acf across all libraryfolders.vdf drives
    /// 3) ISteamApps001::GetAppData local Steam client metadata
    /// 4) Automatic background Steam Store API lookup (resolves unowned games friends play, like App 1903340!)
    /// </summary>
    public static string ResolveAnySteamAppName(SteamClientBridge bridge, AppSettingsService settings, uint appId)
    {
        if (appId == 0) return string.Empty;

        if (s_appNameCache.TryGetValue(appId, out string? memName) && !IsPlaceholderAppName(memName, appId))
            return memName;

        if (settings.Data.CachedSteamAppNames.TryGetValue(appId, out string? savedName) && !string.IsNullOrWhiteSpace(savedName))
        {
            s_appNameCache[appId] = savedName;
            return savedName;
        }

        string localInstalled = GetInstalledAppName(bridge.SteamDirectory, appId);
        if (!IsPlaceholderAppName(localInstalled, appId))
        {
            RememberResolvedName(settings, appId, localInstalled);
            return localInstalled;
        }

        string steamApiName = bridge.GetAppDataName(appId);
        if (!string.IsNullOrWhiteSpace(steamApiName))
        {
            RememberResolvedName(settings, appId, steamApiName);
            return steamApiName;
        }

        // Kick off non-blocking Steam Store lookup (at most once every 2 minutes per AppID)
        long now = Environment.TickCount64;
        if (!s_storeLookupAttemptMs.TryGetValue(appId, out long prev) || now - prev > 120_000)
        {
            s_storeLookupAttemptMs[appId] = now;
            _ = FetchAppNameFromSteamStoreAsync(settings, appId);
        }

        return string.Empty;
    }

    private static bool IsPlaceholderAppName(string? name, uint appId) =>
        string.IsNullOrWhiteSpace(name) || name == $"App {appId}";

    private static void RememberResolvedName(AppSettingsService settings, uint appId, string resolvedName)
    {
        s_appNameCache[appId] = resolvedName;
        if (!settings.Data.CachedSteamAppNames.TryGetValue(appId, out string? cur) || cur != resolvedName)
        {
            settings.Data.CachedSteamAppNames[appId] = resolvedName;
            settings.Save();
        }
    }

    private static async Task FetchAppNameFromSteamStoreAsync(AppSettingsService settings, uint appId)
    {
        try
        {
            string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&filters=basic";
            string json = await s_httpClient.GetStringAsync(url).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(appId.ToString(), out var appNode) &&
                appNode.TryGetProperty("success", out var succ) && succ.GetBoolean() &&
                appNode.TryGetProperty("data", out var dataNode) &&
                dataNode.TryGetProperty("name", out var nameNode))
            {
                string? officialName = nameNode.GetString();
                if (!string.IsNullOrWhiteSpace(officialName))
                {
                    s_appNameCache[appId] = officialName;
                    OnStoreAppNameResolved?.Invoke(appId, officialName);
                }
            }
        }
        catch { }
    }

    public static List<string> GetLibraryFolders(string steamDir)
    {
        var folders = new List<string>();
        if (string.IsNullOrEmpty(steamDir) || !Directory.Exists(steamDir)) return folders;

        folders.Add(steamDir);
        string vdfPath = Path.Combine(steamDir, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath)) return folders;

        try
        {
            string text = File.ReadAllText(vdfPath, Encoding.UTF8);
            foreach (Match m in s_pathRegex.Matches(text))
            {
                string raw = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(raw) && !folders.Contains(raw, StringComparer.OrdinalIgnoreCase))
                    folders.Add(raw);
            }
        }
        catch { }
        return folders;
    }

    public static string GetInstalledAppName(string steamDir, uint appId)
    {
        if (s_appNameCache.TryGetValue(appId, out string? cached))
            return cached;

        foreach (string folder in GetLibraryFolders(steamDir))
        {
            string acf = Path.Combine(folder, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(acf)) continue;
            try
            {
                string content = File.ReadAllText(acf, Encoding.UTF8);
                var m = s_nameRegex.Match(content);
                if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
                {
                    string found = m.Groups[1].Value;
                    s_appNameCache[appId] = found;
                    return found;
                }
            }
            catch { }
        }

        string fallback = $"App {appId}";
        s_appNameCache[appId] = fallback;
        return fallback;
    }

    public static bool IsInstalledSteamGame(string steamDir, uint appId)
    {
        foreach (string folder in GetLibraryFolders(steamDir))
        {
            if (File.Exists(Path.Combine(folder, "steamapps", $"appmanifest_{appId}.acf")))
                return true;
        }
        return false;
    }

    public static bool IsSteamUtilityTool(uint appId, string name) =>
        appId is 480 or 228980 ||
        name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("SteamVR", StringComparison.OrdinalIgnoreCase);

    public static uint GetRegistryRunningAppId(string steamDir)
    {
        long now = Environment.TickCount64;
        if (now - s_lastRegPollTick < 500)
            return s_cachedRegApp;
        s_lastRegPollTick = now;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("RunningAppID") is int val && val > 0)
            {
                uint app = (uint)val;
                if ((app & 0x80000000u) == 0 && IsInstalledSteamGame(steamDir, app))
                {
                    string name = GetInstalledAppName(steamDir, app);
                    if (!IsSteamUtilityTool(app, name))
                    {
                        s_cachedRegApp = app;
                        return app;
                    }
                }
            }
        }
        catch { }

        s_cachedRegApp = 0;
        return 0;
    }

    public static Dictionary<uint, (string Name, long LastPlayed)> ReadShortcutsVdf(string steamDir, uint accountId)
    {
        var map = new Dictionary<uint, (string, long)>();
        if (string.IsNullOrEmpty(steamDir) || accountId == 0) return map;

        string path = Path.Combine(steamDir, "userdata", accountId.ToString(), "config", "shortcuts.vdf");
        if (!File.Exists(path)) return map;

        try
        {
            byte[] data = File.ReadAllBytes(path);
            int pos = 0;
            int depth = 0;
            bool hasId = false;
            uint id = 0;
            uint lastPlayed = 0;
            string appName = "";
            string exe = "";

            while (pos < data.Length)
            {
                byte type = data[pos++];
                if (type == 0x08)
                {
                    if (depth == 2 && !string.IsNullOrWhiteSpace(appName))
                    {
                        uint shortcutId = hasId ? id : (ComputeCrc32(exe + appName) | 0x80000000u);
                        map[shortcutId] = (appName, lastPlayed);
                    }
                    if (--depth < 0) break;
                    continue;
                }

                if (!TryReadCString(data, ref pos, out string key)) break;

                switch (type)
                {
                    case 0x00:
                        if (++depth == 2)
                        {
                            hasId = false;
                            id = 0;
                            lastPlayed = 0;
                            appName = "";
                            exe = "";
                        }
                        break;
                    case 0x01:
                        if (!TryReadCString(data, ref pos, out string val)) return map;
                        if (depth == 2)
                        {
                            if (key.Equals("AppName", StringComparison.OrdinalIgnoreCase)) appName = val;
                            else if (key.Equals("Exe", StringComparison.OrdinalIgnoreCase)) exe = val;
                        }
                        break;
                    case 0x02:
                        if (pos + 4 > data.Length) return map;
                        uint uval = BitConverter.ToUInt32(data, pos);
                        pos += 4;
                        if (depth == 2)
                        {
                            if (key.Equals("appid", StringComparison.OrdinalIgnoreCase)) { id = uval; hasId = true; }
                            else if (key.Equals("LastPlayTime", StringComparison.OrdinalIgnoreCase)) lastPlayed = uval;
                        }
                        break;
                    case 0x03 or 0x04 or 0x06:
                        pos += 4;
                        break;
                    case 0x07 or 0x0A:
                        pos += 8;
                        break;
                    default:
                        return map;
                }
            }
        }
        catch { }

        return map;
    }

    public static string ResolveGameDisplayName(SteamClientBridge bridge, CGameID gameId, string? tempProgramName = null, bool isScreenShare = false, bool french = true)
    {
        if (!gameId.IsValid) return french ? "Aucun jeu détecté" : "No game running";
        if (isScreenShare) return french ? "Partage d'Écran Complet (Bureau / Game Pass)" : "Full Screen Share (Desktop / Game Pass)";
        if (!string.IsNullOrEmpty(tempProgramName)) return tempProgramName;

        if (gameId.IsSteamApp)
        {
            string local = GetInstalledAppName(bridge.SteamDirectory, gameId.AppId);
            if (!local.StartsWith("App ", StringComparison.Ordinal)) return local;
            string apiName = bridge.GetAppDataName(gameId.AppId);
            return !string.IsNullOrEmpty(apiName) ? apiName : local;
        }

        if (gameId.IsShortcut)
        {
            uint accountId = bridge.GetMySteamID().AccountId;
            var sc = ReadShortcutsVdf(bridge.SteamDirectory, accountId);
            if (sc.TryGetValue(gameId.ModId, out var entry) && !string.IsNullOrWhiteSpace(entry.Name))
                return entry.Name;
            return french ? "Jeu Non-Steam" : "Non-Steam Game";
        }

        return $"Game {gameId.Value}";
    }

    public static string? FindGameArtwork(string steamDir, CGameID gameId, uint accountId, bool preferWideHero = true)
    {
        if (string.IsNullOrEmpty(steamDir) || !gameId.IsValid) return null;

        if (gameId.IsSteamApp)
        {
            uint appId = gameId.AppId;
            string cacheRoot = Path.Combine(steamDir, "appcache", "librarycache");
            string appDir = Path.Combine(cacheRoot, appId.ToString());

            string[] names = preferWideHero
                ? ["library_hero.jpg", "library_hero.png", "header.jpg", "library_header.jpg"]
                : ["header.jpg", "library_header.jpg", "library_hero.jpg", "library_hero.png"];

            string? direct = FindFirstInDirOrSubdirs(appDir, names);
            if (direct != null) return direct;

            string[] flat = preferWideHero
                ? [$"{appId}_library_hero.jpg", $"{appId}_header.jpg"]
                : [$"{appId}_header.jpg", $"{appId}_library_hero.jpg"];
            foreach (string f in flat)
            {
                string full = Path.Combine(cacheRoot, f);
                if (File.Exists(full)) return full;
            }
        }
        else if (gameId.IsShortcut && accountId != 0)
        {
            string grid = Path.Combine(steamDir, "userdata", accountId.ToString(), "config", "grid");
            if (Directory.Exists(grid))
            {
                uint id = gameId.ModId;
                ulong id64 = gameId.Value;
                string[] candidates =
                [
                    $"{id}_hero.png", $"{id}_hero.jpg", $"{id}.png", $"{id}.jpg",
                    $"{id64}.png", $"{id64}.jpg"
                ];
                foreach (string c in candidates)
                {
                    string full = Path.Combine(grid, c);
                    if (File.Exists(full)) return full;
                }
            }
        }

        return null;
    }

    public static List<RecentSteamGame> GetRecentGames(string steamDir, uint accountId, int maxCount = 24)
    {
        var results = new List<RecentSteamGame>();
        if (string.IsNullOrEmpty(steamDir)) return results;

        var lastPlayedMap = new Dictionary<uint, long>();
        if (accountId != 0)
        {
            string localConfigPath = Path.Combine(steamDir, "userdata", accountId.ToString(), "config", "localconfig.vdf");
            if (File.Exists(localConfigPath))
            {
                try
                {
                    string vdf = File.ReadAllText(localConfigPath, Encoding.UTF8);
                    lastPlayedMap = ParseLocalConfigLastPlayed(vdf);
                }
                catch { }
            }
        }

        // Scan ALL installed Steam games across every Steam library folder (even games never launched yet!)
        var seenApps = new HashSet<uint>();
        foreach (string folder in GetLibraryFolders(steamDir))
        {
            string steamAppsDir = Path.Combine(folder, "steamapps");
            if (!Directory.Exists(steamAppsDir)) continue;

            try
            {
                foreach (string acfPath in Directory.GetFiles(steamAppsDir, "appmanifest_*.acf"))
                {
                    string fileName = Path.GetFileNameWithoutExtension(acfPath);
                    if (!uint.TryParse(fileName.AsSpan("appmanifest_".Length), out uint appId) || appId == 0)
                        continue;
                    if (!seenApps.Add(appId)) continue;

                    string name = GetInstalledAppName(steamDir, appId);
                    if (IsSteamUtilityTool(appId, name)) continue;

                    var gid = new CGameID(appId);
                    long played = lastPlayedMap.GetValueOrDefault(appId, 0L);
                    results.Add(new RecentSteamGame(
                        gid,
                        name,
                        played,
                        false,
                        FindGameArtwork(steamDir, gid, accountId, preferWideHero: false)));
                }
            }
            catch { }
        }

        // Also include all Non-Steam shortcuts from shortcuts.vdf
        if (accountId != 0)
        {
            foreach (var kv in ReadShortcutsVdf(steamDir, accountId))
            {
                var gid = CGameID.FromShortcutId(kv.Key);
                results.Add(new RecentSteamGame(
                    gid,
                    kv.Value.Name,
                    kv.Value.LastPlayed,
                    true,
                    FindGameArtwork(steamDir, gid, accountId, preferWideHero: false)));
            }
        }

        return results
            .OrderByDescending(g => g.LastPlayedUnix)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(maxCount)
            .ToList();
    }

    private static Dictionary<uint, long> ParseLocalConfigLastPlayed(string vdf)
    {
        var map = new Dictionary<uint, long>();
        string[] expectedPath = ["UserLocalConfigStore", "Software", "Valve", "Steam", "apps"];
        var stack = new List<string>(12);
        string currentKey = "";
        bool haveKey = false;
        int i = 0;
        int n = vdf.Length;

        while (i < n)
        {
            char c = vdf[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && vdf[i + 1] == '/')
            {
                while (i < n && vdf[i] != '\n') i++;
                continue;
            }
            if (c == '{')
            {
                stack.Add(haveKey ? currentKey : "");
                haveKey = false;
                i++;
                continue;
            }
            if (c == '}')
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                haveKey = false;
                i++;
                continue;
            }

            string token;
            if (c == '"')
            {
                int start = ++i;
                var sb = new StringBuilder();
                while (i < n && vdf[i] != '"')
                {
                    if (vdf[i] == '\\' && i + 1 < n) i++;
                    sb.Append(vdf[i]);
                    i++;
                }
                i++;
                token = sb.ToString();
            }
            else
            {
                int start = i;
                while (i < n && !char.IsWhiteSpace(vdf[i]) && vdf[i] != '{' && vdf[i] != '}' && vdf[i] != '"')
                    i++;
                token = vdf.Substring(start, i - start);
            }

            if (!haveKey)
            {
                currentKey = token;
                haveKey = true;
                continue;
            }

            haveKey = false;
            if (stack.Count == 6 && currentKey.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase))
            {
                bool match = true;
                for (int level = 0; level < 5; level++)
                {
                    if (!stack[level].Equals(expectedPath[level], StringComparison.OrdinalIgnoreCase))
                    {
                        match = false;
                        break;
                    }
                }
                if (match && uint.TryParse(stack[5], out uint appId) && appId > 0 &&
                    long.TryParse(token, out long ts) && ts > 0)
                {
                    map[appId] = ts;
                }
            }
        }
        return map;
    }

    private static string? FindFirstInDirOrSubdirs(string dir, string[] fileNames)
    {
        if (!Directory.Exists(dir)) return null;
        foreach (string name in fileNames)
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        try
        {
            foreach (string sub in Directory.GetDirectories(dir))
            {
                foreach (string name in fileNames)
                {
                    string p = Path.Combine(sub, name);
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    private static bool TryReadCString(byte[] data, ref int pos, out string value)
    {
        int end = Array.IndexOf(data, (byte)0, pos);
        if (end < 0)
        {
            value = "";
            return false;
        }
        value = Encoding.UTF8.GetString(data, pos, end - pos);
        pos = end + 1;
        return true;
    }

    private static uint ComputeCrc32(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1u)));
        }
        return ~crc;
    }
}
