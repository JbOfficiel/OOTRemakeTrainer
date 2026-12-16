using System.Text.Json;

namespace Trainer.Core.Longshot;

/// <summary>A Longshot mod loaded with the running game that may write the same values as one of the trainer's cheats.</summary>
public sealed record ActiveMod(string Name, string[] CheatKinds, bool Certain);

/// <summary>
/// Reads (never writes) which Longshot mods the running game loaded: patch mods are listed in the build's
/// longshot_build.json; memory cheats ("cheats" folders) are only listed in the profile, so the profile is identified as
/// the most recently played one using this game whose enabled mods include all of the build's patch mods.
/// </summary>
public static class LongshotMods
{
    static readonly (string kind, string[] words)[] Map =
    {
        ("life", new[] { "vie", "life", "coeur", "heart", "health" }),
        ("magic", new[] { "magie", "magic" }),
        ("rupees", new[] { "rubis", "rupee", "rupi" }),
        ("ammo", new[] { "munition", "ammo", "fleche", "arrow", "bombe", "bomb", "noix", "nut", "graine", "seed", "baton", "stick" }),
        ("skulltulas", new[] { "skulltula" }),
        ("timers", new[] { "chrono", "timer", "temps" }),
        ("epona", new[] { "epona", "carotte", "carrot" }),
        ("invisible", new[] { "invisib" }),
        ("keys", new[] { "small key", "smallkey", "petites cl" }),
        ("dungeonmap", new[] { "compass", "boussole", "dungeon map", "carte des donjons" }),
    };

    public static string[] KindsOf(string name)
    {
        var n = name.ToLowerInvariant();
        return Map.Where(m => m.words.Any(n.Contains)).Select(m => m.kind).ToArray();
    }

    public static List<ActiveMod> Detect(LongshotVersion v)
    {
        var result = new List<ActiveMod>();
        var buildIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(v.BuildDir, "longshot_build.json")));
            if (doc.RootElement.TryGetProperty("mods", out var m) && m.TryGetProperty("mods", out var ml) && ml.ValueKind == JsonValueKind.Array)
                foreach (var e in ml.EnumerateArray()) if (e.TryGetProperty("id", out var id) && id.GetString() is { } s) buildIds.Add(s);
        }
        catch { }

        // versions/<v>/builds/<hash>/ → launcher root
        string? root = null;
        try { root = Directory.GetParent(v.BuildDir)?.Parent?.Parent?.FullName; } catch { }
        (DateTime played, List<(string id, string path)> mods)? best = null;
        if (root != null && Directory.Exists(Path.Combine(root, "profiles")))
            foreach (var dir in Directory.EnumerateDirectories(Path.Combine(root, "profiles")))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "profile.json")));
                    var r = doc.RootElement;
                    string game = r.TryGetProperty("game", out var g) ? (g.GetString() ?? "").Replace(@"\\?\", "") : "";
                    if (v.GameFile.Length > 0 && !string.Equals(Path.GetFileName(game), Path.GetFileName(v.GameFile), StringComparison.OrdinalIgnoreCase)) continue;
                    var on = new List<(string, string)>();
                    if (r.TryGetProperty("mods", out var ml) && ml.ValueKind == JsonValueKind.Array)
                        foreach (var e in ml.EnumerateArray())
                            if (e.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True)
                                on.Add((e.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "", Path.Combine(dir, e.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "")));
                    if (!buildIds.All(b => on.Any(x => string.Equals(x.Item1, b, StringComparison.OrdinalIgnoreCase)))) continue;
                    DateTime played = r.TryGetProperty("last_played", out var lp) && DateTime.TryParse(lp.GetString(), out var t) ? t : DateTime.MinValue;
                    if (best == null || played > best.Value.played) best = (played, on);
                }
                catch { }
            }

        if (best != null)
            foreach (var (id, path) in best.Value.mods)
            {
                bool inBuild = buildIds.Contains(id);
                bool cheats = Directory.Exists(Path.Combine(path, "cheats"));
                if (!inBuild && !cheats) continue;   // not loaded by this build (e.g. RomFS-only or disabled parts)
                string name = Path.GetFileName(path.TrimEnd('\\', '/'));
                if (name.Length == 0) name = id;
                result.Add(new ActiveMod(inBuild ? name : name + " (cheat mémoire, s'il est coché dans F1 > Mods)", KindsOf(id + " " + name), inBuild));
            }
        else
            foreach (var id in buildIds) result.Add(new ActiveMod(id.StartsWith("local/") ? id[6..] : id, KindsOf(id), true));
        return result;
    }
}
