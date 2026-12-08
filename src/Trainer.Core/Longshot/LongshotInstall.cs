using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

/// <summary>What is running: Longshot build and game file, read from the files Longshot writes beside its executable.</summary>
public sealed record LongshotVersion(
    string ExePath, string Longshot, string Source, string TranslatorStamp, string GameFile, string TitleId, string GameVersion,
    string ImageSha, string ProfileStamp, int ModCount, string BuildDir)
{
    /// <summary>Key of the resolution cache: changes with any Longshot rebuild or game update.</summary>
    public string CacheKey => $"{Longshot}|{TranslatorStamp}|{ImageSha}|{TitleId}|{GameVersion}";
    public string Short => $"Longshot {Longshot} · jeu {TitleId} v{GameVersion}";
}

public static class LongshotInstall
{
    /// <summary>Process names used by Longshot builds for the game itself (older builds used longshot.exe).</summary>
    public static readonly string[] GameProcessNames = { "longshot-game", "longshot" };

    /// <summary>The game process: among Longshot processes, the one holding the guest address space.</summary>
    public static Process? FindGameProcess(Func<Process, bool> hasGuest)
    {
        foreach (var name in GameProcessNames)
            foreach (var p in Process.GetProcessesByName(name).OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0; } }))
            {
                try { if (!p.HasExited && hasGuest(p)) return p; } catch { }
            }
        return null;
    }

    public static IEnumerable<Process> Candidates() => GameProcessNames.SelectMany(Process.GetProcessesByName);

    public static LongshotVersion Read(string exePath)
    {
        string dir = Path.GetDirectoryName(exePath) ?? "";
        string ls = "?", src = "?", tr = "?", nup = "", sha = "?", prof = "?"; int mods = 0;
        try
        {
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "longshot_version.txt")))
            {
                int i = line.IndexOf('='); if (i < 0) continue;
                var (k, v) = (line[..i].Trim(), line[(i + 1)..].Trim());
                if (k == "version") ls = v; else if (k == "source") src = v; else if (k == "translator_stamp") tr = v;
            }
        }
        catch { }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "longshot_build.json")));
            var r = doc.RootElement;
            if (r.TryGetProperty("game", out var g) && g.TryGetProperty("nup", out var n)) nup = n.GetString() ?? "";
            if (r.TryGetProperty("files", out var f) && f.TryGetProperty("data/image.bin", out var img) && img.TryGetProperty("sha256", out var s)) sha = s.GetString() ?? "?";
            if (r.TryGetProperty("stamp", out var st) && st.TryGetProperty("profile", out var pr)) prof = pr.GetString() ?? "?";
            if (r.TryGetProperty("mods", out var m) && m.TryGetProperty("mods", out var ml) && ml.ValueKind == JsonValueKind.Array) mods = ml.GetArrayLength();
            if (ls == "?" && r.TryGetProperty("builder", out var b)) ls = b.GetString() ?? "?";
        }
        catch { }
        if (sha == "?")
            try { using var fs = File.OpenRead(Path.Combine(dir, "data", "image.bin")); sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant(); } catch { }
        string file = nup.Replace(@"\\?\", "");
        var mt = Regex.Match(Path.GetFileName(file), @"\[([0-9A-Fa-f]{16})\]\[v(\d+)\]");
        return new LongshotVersion(exePath, ls, src, tr, file, mt.Success ? mt.Groups[1].Value.ToUpperInvariant() : "?", mt.Success ? mt.Groups[2].Value : "?",
            sha.Length > 16 ? sha[..16] : sha, prof, mods, dir);
    }
}
