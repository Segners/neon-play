using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NeonPlay.Core;

/// <summary>
/// Dual-Layer Self-Healing Steam Binary Resolver:
/// Layer 1: Scans SteamUI.dll PE .text section to auto-discover IClientEngine vtable slots
///          (GetIClientRemoteClientManager, GetIClientShortcuts, GetIClientControllerSerialized)
///          even when Valve adds/removes interfaces in IClientEngine!
/// Layer 2: Disassembles x86-64 vtable method prologues in steamclient64.dll looking for
///          RIP-relative LEA instructions loading Valve's embedded telemetry method-name strings.
/// </summary>
public static unsafe class SteamVTableScanner
{
    private static readonly ConcurrentQueue<string> s_logs = new();
    public static event Action<string>? OnLogLine;

    public static void Log(string message)
    {
        string scrubbed = ScrubSensitive(message);
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {scrubbed}";
        s_logs.Enqueue(line);
        while (s_logs.Count > 400 && s_logs.TryDequeue(out _)) { }
        OnLogLine?.Invoke(line);
    }

    public static IReadOnlyList<string> GetLogs() => s_logs.ToArray();

    private static string ScrubSensitive(string line)
    {
        // Hide live s.team connect codes so logs are safe to share publicly
        int idx = line.IndexOf("s.team/", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            int end = idx + 7;
            while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] != '"')
                end++;
            line = string.Concat(line.AsSpan(0, idx), "s.team/<lien-masqué>", line.AsSpan(end));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile) && userProfile.Length > 4)
        {
            line = line.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        return line;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, nuint dwLength);

    public static bool TryGetPeImageBounds(IntPtr anyAddrInModule, out nuint baseAddr, out nuint endAddr)
    {
        baseAddr = 0;
        endAddr = 0;
        if (anyAddrInModule == IntPtr.Zero) return false;

        if (VirtualQuery(anyAddrInModule, out var mbi, (nuint)sizeof(MEMORY_BASIC_INFORMATION)) == 0)
            return false;

        nuint modBase = (nuint)mbi.AllocationBase;
        if (modBase == 0) return false;

        byte* p = (byte*)modBase;
        // MZ signature
        if (p[0] != (byte)'M' || p[1] != (byte)'Z') return false;
        int peOffset = *(int*)(p + 0x3C);
        if (peOffset <= 0 || peOffset > 0x1000) return false;

        byte* nt = p + peOffset;
        if (nt[0] != (byte)'P' || nt[1] != (byte)'E' || nt[2] != 0 || nt[3] != 0)
            return false;

        // IMAGE_NT_HEADERS64: Signature (4) + FileHeader (20) + OptionalHeader
        // SizeOfImage is at OptionalHeader + 56 = nt + 24 + 56 = nt + 80
        uint sizeOfImage = *(uint*)(nt + 80);
        if (sizeOfImage < 0x1000 || sizeOfImage > 0x40000000) return false;

        baseAddr = modBase;
        endAddr = modBase + sizeOfImage;
        return true;
    }

    private sealed record LoadedName(string Name, int ByteOffset);

    private static List<LoadedName> ExtractStubNames(nuint fnAddr, nuint modLo, nuint modHi)
    {
        var result = new List<LoadedName>(4);
        if (fnAddr < modLo || fnAddr >= modHi) return result;

        byte* p = (byte*)fnAddr;
        for (int k = 0; k < 400 && result.Count < 8; k++)
        {
            if (fnAddr + (nuint)k + 7 > modHi) break;

            byte rex = p[k];
            if (rex != 0x48 && rex != 0x4C && rex != 0x49 && rex != 0x4D)
                continue;
            if (p[k + 1] != 0x8D) // LEA
                continue;
            if ((p[k + 2] & 0xC7) != 0x05) // RIP-relative ModRM (mod=00, r/m=101)
                continue;

            int disp = *(int*)(p + k + 3);
            long targetSigned = (long)(fnAddr + (nuint)k + 7) + disp;
            if (targetSigned <= 0) continue;
            nuint target = (nuint)targetSigned;
            if (target < modLo || target >= modHi) continue;

            byte* s = (byte*)target;
            int len = 0;
            bool bad = false;
            while (len < 96 && target + (nuint)len < modHi)
            {
                byte c = s[len];
                if (c == 0) break;
                if (c < 32 || c > 126) { bad = true; break; }
                len++;
            }
            if (bad || len < 6 || len >= 96) continue;

            // Validate C++ identifier (rejects file paths or format strings)
            byte c0 = s[0];
            bool validId = (c0 >= 'A' && c0 <= 'Z') || (c0 >= 'a' && c0 <= 'z') || c0 == '_';
            int letters = 0;
            for (int i = 0; i < len && validId; i++)
            {
                byte c = s[i];
                bool isAlpha = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
                bool isDigit = c >= '0' && c <= '9';
                if (!isAlpha && !isDigit && c != '_') validId = false;
                else if (isAlpha) letters++;
            }

            if (validId && letters >= 4)
            {
                string name = Encoding.ASCII.GetString(s, len);
                result.Add(new LoadedName(name, k));
            }
        }
        return result;
    }

    public static Dictionary<string, int> ScanInterfaceVTable(IntPtr ifacePtr, string label)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (ifacePtr == IntPtr.Zero) return map;

        IntPtr* vtable = *(IntPtr**)ifacePtr;
        if (vtable == null || vtable[0] == IntPtr.Zero) return map;

        if (!TryGetPeImageBounds(vtable[0], out nuint modLo, out nuint modHi))
        {
            Log($"[VTable] Échec lecture image PE pour {label}");
            return map;
        }

        nuint vtAddr = (nuint)vtable;
        var perSlotNames = new List<List<LoadedName>>();
        var frequency = new Dictionary<string, int>(StringComparer.Ordinal);

        for (int i = 0; i < 400; i++)
        {
            nuint slotAddr = vtAddr + (nuint)(i * sizeof(IntPtr));
            if (slotAddr + (nuint)sizeof(IntPtr) > modHi) break;

            nuint fn = (nuint)vtable[i];
            if (fn < modLo || fn >= modHi) break;

            var names = ExtractStubNames(fn, modLo, modHi);
            perSlotNames.Add(names);

            var seenInThisSlot = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ln in names)
            {
                if (seenInThisSlot.Add(ln.Name))
                {
                    frequency[ln.Name] = frequency.GetValueOrDefault(ln.Name) + 1;
                }
            }
        }

        int commonThreshold = Math.Max(2, perSlotNames.Count / 4);
        var bestByteOffset = new Dictionary<string, int>(StringComparer.Ordinal);

        for (int i = 0; i < perSlotNames.Count; i++)
        {
            foreach (var ln in perSlotNames[i])
            {
                if (frequency[ln.Name] > commonThreshold)
                    continue; // Interface-wide scope string, skip

                if (!bestByteOffset.TryGetValue(ln.Name, out int prevAt) || ln.ByteOffset < prevAt)
                {
                    map[ln.Name] = i;
                    bestByteOffset[ln.Name] = ln.ByteOffset;
                }
                break;
            }
        }

        Log($"[VTable] {label}: {map.Count} méthodes internes résolues dynamiquement sur {perSlotNames.Count} slots.");
        return map;
    }

    /// <summary>
    /// Layer 1 PE Scanner: Reads SteamUI.dll on disk to discover the exact IClientEngine vtable slot
    /// for getters like GetIClientRemoteClientManager, GetIClientShortcuts, and GetIClientControllerSerialized.
    /// </summary>
    public static Dictionary<string, int> DiscoverEngineSlotsFromSteamUi(string steamDir)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        string steamUiPath = Path.Combine(steamDir, "steamui.dll");
        if (!File.Exists(steamUiPath))
        {
            Log($"[SteamUI] steamui.dll introuvable dans {steamDir}");
            return result;
        }

        byte[] file;
        try
        {
            file = File.ReadAllBytes(steamUiPath);
        }
        catch (Exception ex)
        {
            Log($"[SteamUI] Lecture impossible: {ex.Message}");
            return result;
        }

        if (file.Length < 0x400 || file[0] != (byte)'M' || file[1] != (byte)'Z')
            return result;

        int pe = BitConverter.ToInt32(file, 0x3C);
        if (pe <= 0 || pe > file.Length - 24) return result;
        if (file[pe] != (byte)'P' || file[pe + 1] != (byte)'E' || file[pe + 2] != 0 || file[pe + 3] != 0)
            return result;

        ushort machine = BitConverter.ToUInt16(file, pe + 4);
        if (machine != 0x8664) return result; // x64 PE

        ushort numSections = BitConverter.ToUInt16(file, pe + 6);
        ushort optSize = BitConverter.ToUInt16(file, pe + 20);
        int secTable = pe + 24 + optSize;
        if (numSections == 0 || secTable + numSections * 40 > file.Length)
            return result;

        var sections = new List<(uint Rva, uint Raw, uint RawSize, bool IsCode)>(numSections);
        for (int i = 0; i < numSections; i++)
        {
            int o = secTable + i * 40;
            uint rva = BitConverter.ToUInt32(file, o + 12);
            uint rawSize = BitConverter.ToUInt32(file, o + 16);
            uint raw = BitConverter.ToUInt32(file, o + 20);
            uint chars = BitConverter.ToUInt32(file, o + 36);
            if (raw <= file.Length && rawSize <= file.Length - raw)
            {
                sections.Add((rva, raw, rawSize, (chars & 0x20000020u) != 0));
            }
        }

        string[] targets =
        [
            "GetIClientRemoteClientManager",
            "GetIClientShortcuts",
            "GetIClientControllerSerialized"
        ];

        ReadOnlySpan<byte> fileSpan = file;
        foreach (string getterName in targets)
        {
            byte[] needle = Encoding.ASCII.GetBytes(getterName + " returned NULL");
            int found = fileSpan.IndexOf(needle);
            if (found < 0) continue;

            // Rewind to start of full null-terminated log string ("ClientAPI_Init (GlobalInstance): GetIClient...")
            int strStart = found;
            while (strStart > 0 && found - strStart < 256 && file[strStart - 1] != 0)
                strStart--;

            long msgRva = -1;
            foreach (var sec in sections)
            {
                if (strStart >= sec.Raw && strStart < sec.Raw + sec.RawSize)
                {
                    msgRva = (long)sec.Rva + (strStart - (int)sec.Raw);
                    break;
                }
            }
            if (msgRva < 0) continue;

            int resolvedSlot = -1;
            bool ambiguous = false;

            foreach (var sec in sections)
            {
                if (!sec.IsCode || sec.RawSize < 48) continue;
                int limit = (int)(sec.Raw + sec.RawSize - 7);
                for (int i = (int)sec.Raw + 24; i <= limit && !ambiguous; i++)
                {
                    byte b0 = file[i];
                    if ((b0 != 0x48 && b0 != 0x4C) || file[i + 1] != 0x8D || (file[i + 2] & 0xC7) != 0x05)
                        continue;

                    int rel = BitConverter.ToInt32(file, i + 3);
                    long targetRva = (long)sec.Rva + (i - (int)sec.Raw) + 7 + rel;
                    if (targetRva != msgRva) continue;

                    // Walk backwards up to 32 bytes for: 48 8B 01 (mov rax, [rcx]) followed by FF 90 disp32 (call [rax + slot*8])
                    for (int back = 6; back <= 32 && back <= i - (int)sec.Raw - 3; back++)
                    {
                        int c = i - back;
                        if (file[c] == 0xFF && file[c + 1] == 0x90 &&
                            file[c - 3] == 0x48 && file[c - 2] == 0x8B && file[c - 1] == 0x01)
                        {
                            int disp = BitConverter.ToInt32(file, c + 2);
                            if (disp > 0 && disp % 8 == 0 && disp / 8 < 1000)
                            {
                                int candidate = disp / 8;
                                if (resolvedSlot >= 0 && resolvedSlot != candidate)
                                    ambiguous = true;
                                else
                                    resolvedSlot = candidate;
                            }
                            break;
                        }
                    }
                }
            }

            if (resolvedSlot > 0 && !ambiguous)
            {
                result[getterName] = resolvedSlot;
                Log($"[SteamUI] Auto-découverte {getterName} -> IClientEngine slot #{resolvedSlot}");
            }
        }

        return result;
    }

    public static bool CallEnginePipeGetter(IntPtr enginePtr, int slot, int pipe, out IntPtr ifaceOut)
    {
        ifaceOut = IntPtr.Zero;
        if (enginePtr == IntPtr.Zero || slot <= 0) return false;

        IntPtr* vt = *(IntPtr**)enginePtr;
        if (vt == null || vt[0] == IntPtr.Zero) return false;
        if (!TryGetPeImageBounds(vt[0], out nuint modLo, out nuint modHi)) return false;

        nuint slotAddr = (nuint)vt + (nuint)(slot * sizeof(IntPtr));
        if (slotAddr + (nuint)sizeof(IntPtr) > modHi) return false;

        IntPtr fnPtr = vt[slot];
        if ((nuint)fnPtr < modLo || (nuint)fnPtr >= modHi) return false;

        var fn = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)fnPtr;
        IntPtr got = fn(enginePtr, pipe);
        if (got == IntPtr.Zero) return false;

        // Validate returned object vtable belongs to steamclient64.dll
        IntPtr gotVt = *(IntPtr*)got;
        if ((nuint)gotVt < modLo || (nuint)gotVt >= modHi) return false;

        ifaceOut = got;
        return true;
    }

    public static bool CallEngineUserPipeGetter(IntPtr enginePtr, int slot, int user, int pipe, out IntPtr ifaceOut)
    {
        ifaceOut = IntPtr.Zero;
        if (enginePtr == IntPtr.Zero || slot <= 0) return false;

        IntPtr* vt = *(IntPtr**)enginePtr;
        if (vt == null || vt[0] == IntPtr.Zero) return false;
        if (!TryGetPeImageBounds(vt[0], out nuint modLo, out nuint modHi)) return false;

        nuint slotAddr = (nuint)vt + (nuint)(slot * sizeof(IntPtr));
        if (slotAddr + (nuint)sizeof(IntPtr) > modHi) return false;

        IntPtr fnPtr = vt[slot];
        if ((nuint)fnPtr < modLo || (nuint)fnPtr >= modHi) return false;

        var fn = (delegate* unmanaged[Cdecl]<IntPtr, int, int, IntPtr>)fnPtr;
        IntPtr got = fn(enginePtr, user, pipe);
        if (got == IntPtr.Zero) return false;

        IntPtr gotVt = *(IntPtr*)got;
        if ((nuint)gotVt < modLo || (nuint)gotVt >= modHi) return false;

        ifaceOut = got;
        return true;
    }
}

public sealed unsafe class NamedVTableProxy
{
    public IntPtr Instance { get; private set; }
    public IReadOnlyDictionary<string, int> Methods => _methods;
    private Dictionary<string, int> _methods = new(StringComparer.Ordinal);

    public bool IsBound => Instance != IntPtr.Zero && _methods.Count > 0;

    public void Bind(IntPtr instance, string label)
    {
        Instance = instance;
        _methods = instance != IntPtr.Zero
            ? SteamVTableScanner.ScanInterfaceVTable(instance, label)
            : new Dictionary<string, int>(StringComparer.Ordinal);
    }

    public bool Has(string name) => _methods.ContainsKey(name);
    public int IndexOf(string name) => _methods.TryGetValue(name, out int idx) ? idx : -1;

    public IntPtr GetFunctionPtr(int slot)
    {
        if (Instance == IntPtr.Zero || slot < 0) return IntPtr.Zero;
        IntPtr* vt = *(IntPtr**)Instance;
        return vt[slot];
    }

    public IntPtr GetFunctionPtr(string name) =>
        _methods.TryGetValue(name, out int slot) ? GetFunctionPtr(slot) : IntPtr.Zero;
}
