using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Findet den Hauptprozess von Discord (oder eines per Umgebungsvariable konfigurierten Prozesses).
/// Discord startet mehrere Prozesse; die Audioausgabe läuft in einem Kindprozess. Deshalb wird die
/// Wurzel des Prozessbaums ermittelt, damit die Windows-Prozessschleife (Process Loopback) den
/// gesamten Discord-Baum erfassen bzw. ausschließen kann.
/// </summary>
public static class ProcessDetector
{
    public const string ProcessNameEnvironmentVariable = "CLIPSTUDIO_DISCORD_PROCESS";
    public const string SpotifyProcessNameEnvironmentVariable = "CLIPSTUDIO_SPOTIFY_PROCESS";

    private static readonly string[] DefaultCandidates = ["Discord", "DiscordPTB", "DiscordCanary"];
    private static readonly string[] DefaultSpotifyCandidates = ["Spotify"];
    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public static DiscordProcessInfo? FindDiscord(string? processNameOverride = null) =>
        FindProcess(DefaultCandidates, ProcessNameEnvironmentVariable, processNameOverride);

    public static DiscordProcessInfo? FindSpotify(string? processNameOverride = null) =>
        FindProcess(DefaultSpotifyCandidates, SpotifyProcessNameEnvironmentVariable, processNameOverride);

    private static DiscordProcessInfo? FindProcess(string[] defaults, string envVar, string? processNameOverride)
    {
        var candidates = GetCandidateNames(processNameOverride, envVar, defaults);
        if (candidates.Count == 0) return null;

        var snapshot = TakeSnapshot();
        if (snapshot.Count == 0) return null;

        var byPid = new Dictionary<uint, ProcessEntry>(snapshot.Count);
        foreach (var p in snapshot) byPid[p.Pid] = p;

        var matching = new List<ProcessEntry>();
        foreach (var p in snapshot)
        {
            if (NameMatches(candidates, p.ExeName))
            {
                matching.Add(p);
            }
        }
        if (matching.Count == 0) return null;

        var matchingPids = new HashSet<uint>(matching.Select(m => m.Pid));
        var roots = new List<ProcessEntry>();
        foreach (var p in matching)
        {
            if (!HasMatchingAncestor(p, matchingPids, byPid))
            {
                roots.Add(p);
            }
        }
        var pool = roots.Count > 0 ? roots : matching;

        // Bevorzugt: Reihenfolge der Kandidaten (Discord vor PTB/Canary), dann frühester Start.
        var ordered = pool
            .Select(p => new
            {
                Entry = p,
                Priority = CandidatePriority(candidates, p.ExeName),
                Start = TryGetStartTime(p.Pid)
            })
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.Start ?? DateTime.MaxValue)
            .ThenBy(x => x.Entry.Pid)
            .ToList();

        var best = ordered[0];
        var rawName = Path.GetFileNameWithoutExtension(best.Entry.ExeName);
        if (string.IsNullOrWhiteSpace(rawName)) rawName = candidates[0];
        return new DiscordProcessInfo((int)best.Entry.Pid, rawName, rawName, best.Start);
    }

    public static List<string> GetCandidateNames(string? processNameOverride = null, string? environmentVariable = null, string[]? defaults = null)
    {
        var defaultNames = defaults ?? DefaultCandidates;
        string? raw = processNameOverride;
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Environment.GetEnvironmentVariable(environmentVariable ?? ProcessNameEnvironmentVariable);
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return [.. defaultNames];
        }

        var result = new List<string>();
        foreach (var part in raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = Path.GetFileNameWithoutExtension(part.Trim());
            if (!string.IsNullOrWhiteSpace(name) && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(name);
            }
        }
        return result.Count > 0 ? result : [.. defaultNames];
    }

    private static bool NameMatches(List<string> candidates, string exeName)
    {
        var name = Path.GetFileNameWithoutExtension(exeName);
        foreach (var c in candidates)
        {
            if (string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static int CandidatePriority(List<string> candidates, string exeName)
    {
        var name = Path.GetFileNameWithoutExtension(exeName);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (string.Equals(candidates[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return int.MaxValue;
    }

    private static bool HasMatchingAncestor(ProcessEntry entry, HashSet<uint> matchingPids, Dictionary<uint, ProcessEntry> byPid)
    {
        uint parent = entry.ParentPid;
        for (int depth = 0; depth < 32 && parent != 0; depth++)
        {
            if (matchingPids.Contains(parent)) return true;
            if (!byPid.TryGetValue(parent, out var parentEntry)) return false;
            if (parentEntry.Pid == parentEntry.ParentPid) return false;
            parent = parentEntry.ParentPid;
        }
        return false;
    }

    private static DateTime? TryGetStartTime(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById(unchecked((int)pid));
            return process.StartTime;
        }
        catch
        {
            return null;
        }
    }

    private static List<ProcessEntry> TakeSnapshot()
    {
        var result = new List<ProcessEntry>(256);
        IntPtr handle = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (handle == IntPtr.Zero || handle == InvalidHandleValue) return result;
        try
        {
            var entry = new ProcessEntry32 { DwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (Process32FirstW(handle, ref entry))
            {
                do
                {
                    result.Add(new ProcessEntry(entry.Th32ProcessID, entry.Th32ParentProcessID, entry.SzExeFile ?? string.Empty));
                    entry.DwSize = (uint)Marshal.SizeOf<ProcessEntry32>();
                }
                while (Process32NextW(handle, ref entry));
            }
        }
        finally
        {
            CloseHandle(handle);
        }
        return result;
    }

    private readonly record struct ProcessEntry(uint Pid, uint ParentPid, string ExeName);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint DwSize;
        public uint CntUsage;
        public uint Th32ProcessID;
        public IntPtr Th32DefaultHeapID;
        public uint Th32ModuleID;
        public uint CntThreads;
        public uint Th32ParentProcessID;
        public int PcPriClassBase;
        public uint DwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
