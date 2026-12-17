using System.Diagnostics;
using System.Text.Json;
using Trainer.Core.Cheats;
using Trainer.Core.Longshot;
using Trainer.Core.Memory;

namespace Trainer.Core;

public enum ConnectionState { NotRunning, Attaching, Connected, Error }

/// <summary>Owns the connection to the running game and runs the cheat loop on a background thread.</summary>
public sealed class GameSession : IDisposable
{
    public const string GameTitle = "The Legend of Zelda: Ocarina of Time (Longshot)";

    public IReadOnlyList<Cheat> Cheats { get; }
    public ConnectionState State { get; private set; } = ConnectionState.NotRunning;
    public string StateText { get; private set; } = "Jeu non détecté";
    public LongshotVersion? Version { get; private set; }
    public string Where { get; private set; } = "";
    public string Engine { get; private set; } = "";
    public event Action<string>? Log;

    readonly string _cachePath;
    readonly object _lock = new();
    readonly Thread _thread;
    volatile bool _stop;
    ProcessMemory? _mem;
    GuestSpace? _guest;
    GameData? _gd;
    LifeLocator? _life;
    DamageBlocker? _blocker;
    MagicLocator? _magic;
    EponaLocator? _epona;
    PresenceLocator? _presence;
    MonsterSight? _sight;
    SmallKeys? _keys;
    readonly Dictionary<string, string> _modWarn = new();
    static string FormatVal(byte[] v) => v.Length == 4 ? BitConverter.ToInt32(v).ToString() : Convert.ToHexString(v);
    ValueHolds? _holds;
    readonly HashSet<string> _activeLastTick = new();
    DateTime _nextAttach = DateTime.MinValue, _nextProbe = DateTime.MinValue;
    int _invalidTicks;
    bool _gdWasValid;

    public GameSession(IEnumerable<Cheat> cheats, string cacheFolder)
    {
        Cheats = cheats.ToList();
        _cachePath = Path.Combine(cacheFolder, "resolution-cache.json");
        _thread = new Thread(Loop) { IsBackground = true, Name = "TrainerLoop", Priority = ThreadPriority.AboveNormal };
    }

    public void Start() => _thread.Start();
    void Emit(string s) => Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {s}");

    void Loop()
    {
        while (!_stop)
        {
            bool busy = false;
            try
            {
                if (_mem == null || !_mem.IsAlive) { if (_mem != null) Detach("Processus du jeu fermé"); if (DateTime.UtcNow >= _nextAttach) TryAttach(); }
                if (_gd != null) busy = TickCheats();
            }
            catch (Exception ex) { Emit("Erreur : " + ex.Message); }
            Thread.Sleep(_gd == null ? 1000 : busy ? 4 : 100);
        }
    }

    // ------------------------------------------------------------------ connection
    void TryAttach()
    {
        _nextAttach = DateTime.UtcNow.AddSeconds(2);
        Process? p = null;
        foreach (var c in LongshotInstall.Candidates())
        {
            try
            {
                using var m = new ProcessMemory(c);
                if (GuestSpace.LooksLikeGuest(m)) { p = c; break; }
            }
            catch { }
        }
        if (p == null)
        {
            SetState(ConnectionState.NotRunning, LongshotInstall.Candidates().Any() ? "Longshot détecté — en attente du démarrage du jeu…" : "Jeu non détecté — lancez Ocarina of Time depuis Longshot");
            return;
        }
        SetState(ConnectionState.Attaching, $"Connexion au processus {p.Id}…");
        ProcessMemory? mem = null;
        try
        {
            mem = new ProcessMemory(p);
            mem.LoadMainImage(p);
            var v = LongshotInstall.Read(mem.ExePath);
            Emit($"Jeu détecté — processus {p.ProcessName} {p.Id} : {mem.ExePath}");
            Emit($"Version : Longshot {v.Longshot} ({v.Source}), traducteur {v.TranslatorStamp}, jeu {v.TitleId} v{v.GameVersion}, image {v.ImageSha}…");
            var mods = LongshotMods.Detect(v);
            _modWarn.Clear();
            if (mods.Count > 0) Emit($"Mods Longshot chargés avec le jeu : {string.Join(", ", mods.Select(m => m.Name))}");
            foreach (var md in mods)
                foreach (var k in md.CheatKinds)
                {
                    _modWarn[k] = _modWarn.TryGetValue(k, out var w) ? w + ", " + md.Name : md.Name;
                }
            foreach (var (k, w) in _modWarn)
                Emit($"Attention : le mod « {w} » agit sur la même chose que le cheat « {Cheats.FirstOrDefault(c => c.Kind == k)?.Name ?? k} ». Utilisez l'un ou l'autre : en cas de conflit le trainer cède et n'écrit plus la valeur.");
            var guest = GuestSpace.Locate(mem, Emit) ?? throw new InvalidOperationException("espace mémoire de la Switch émulée introuvable (le jeu démarre-t-il encore ?)");
            Emit($"Mémoire invitée : base 0x{guest.Base:X}, {guest.Modules.Count} modules, programme principal à 0x{guest.Main.Start:X} (taille 0x{guest.Main.Size:X})");
            var cache = LoadCache();
            ulong? cachedOff = cache.TryGetValue(v.CacheKey, out var co) ? co : null;
            var gd = GameData.Locate(guest, cachedOff, Emit);
            if (gd == null)
            {
                mem.Dispose();
                SetState(ConnectionState.Attaching, "Jeu en cours de démarrage — données de jeu pas encore prêtes");
                _nextAttach = DateTime.UtcNow.AddSeconds(3);
                return;
            }
            ulong off = gd.SlotGuest - guest.Main.Start;
            if (cachedOff != off) { cache[v.CacheKey] = off; SaveCache(cache); Emit($"Résolution mise en cache pour cette version (main+0x{off:X})"); }
            Emit($"GameData : gestionnaire 0x{gd.Mgr:X} — {gd.CountOf(GdType.Bool)} booléens, {gd.CountOf(GdType.Int)} entiers, {gd.CountOf(GdType.Float)} réels (structure et entrées clés validées)");
            lock (_lock)
            {
                _mem = mem; _guest = guest; _gd = gd; Version = v;
                _life = new LifeLocator(guest);
                _magic = new MagicLocator(guest);
                _epona = new EponaLocator(guest);
                _presence = new PresenceLocator(guest);
                _sight = new MonsterSight(guest);
                _keys = new SmallKeys(guest);
                string gk = "lifeguard2|" + v.CacheKey;   // "lifeguard|": first writer seen, sometimes the wrong one
                _blocker = new DamageBlocker(mem, () => LoadCache().TryGetValue(gk, out var r) ? r : null, r => { var cc = LoadCache(); cc[gk] = r; SaveCache(cc); });
                _holds = new ValueHolds(mem);
                _holds.Conflict += (owner, addr, val) =>
                {
                    string mod = _modWarn.TryGetValue(owner, out var w) ? $" (probablement le mod Longshot « {w} »)" : " (un mod Longshot ou un autre outil)";
                    Emit($"Conflit : une autre modification{mod} réécrit en boucle la valeur 0x{addr:X} du cheat « {Cheats.FirstOrDefault(c => c.Kind == owner)?.Name ?? owner} » à {FormatVal(val)}. Le trainer cède et n'y écrit plus, pour éviter le clignotement.");
                };
                _holds.ConflictEnded += (owner, addr) => Emit($"Conflit terminé sur 0x{addr:X} : le trainer reprend le cheat « {Cheats.FirstOrDefault(c => c.Kind == owner)?.Name ?? owner} »");
                _gdWasValid = true; _invalidTicks = 0; _nextProbe = DateTime.MinValue;
                Engine = $"Switch émulée base 0x{guest.Base:X} · GameData main+0x{off:X} · entrées résolues par hash de nom (MurmurHash3)";
                foreach (var c in Cheats) c.Reset();
            }
            Emit("Mode solo : Longshot n'a pas de mode multijoueur, aucun cheat n'agit sur d'autres joueurs.");
            SetState(ConnectionState.Connected, "Connecté à Ocarina of Time");
        }
        catch (Exception ex)
        {
            mem?.Dispose();
            Emit("Connexion impossible : " + ex.Message);
            SetState(ConnectionState.Error, "Connexion impossible (nouvel essai dans quelques secondes) : " + ex.Message);
            _nextAttach = DateTime.UtcNow.AddSeconds(5);
        }
    }

    Dictionary<string, ulong> LoadCache()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, ulong>>(File.ReadAllText(_cachePath)) ?? new(); } catch { return new(); }
    }
    void SaveCache(Dictionary<string, ulong> c)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!); File.WriteAllText(_cachePath, JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true })); } catch { }
    }

    void Detach(string why)
    {
        Emit(why);
        lock (_lock)
        {
            foreach (var c in Cheats) { c.Reset(); c.MarkOff(); c.Compatible = null; c.Compatibility = ""; }
            _holds?.Forget();
            _epona?.Forget(); _sight?.Forget();
            _mem?.Dispose(); _mem = null; _guest = null; _gd = null; _life = null; _blocker = null; _magic = null; _epona = null; _presence = null; _sight = null; _keys = null; _holds = null; Version = null; _activeLastTick.Clear();
            Where = ""; Engine = "";
        }
        SetState(ConnectionState.NotRunning, why);
    }

    void SetState(ConnectionState s, string text) { State = s; StateText = text; }

    CheatContext Ctx() => new() { Guest = _guest!, Gd = _gd!, Life = _life!, Blocker = _blocker!, Magic = _magic!, Epona = _epona!, Presence = _presence!, Sight = _sight!, Keys = _keys!, Holds = _holds!, Log = Emit };

    // ------------------------------------------------------------------ loop
    bool TickCheats()
    {
        lock (_lock)
        {
            if (_gd == null) return false;
            bool valid = _gd.Refresh();
            if (!valid)
            {
                // During a save load / title screen the manager may be rebuilt: cheats pause, nothing is written.
                if (_gdWasValid) Emit("Données de jeu indisponibles (chargement ou écran titre) : cheats en pause, aucune écriture");
                _gdWasValid = false;
                if (++_invalidTicks > 600)
                {
                    // Long invalid: the game was restarted or updated in place; re-resolve from scratch.
                    var gd = GameData.Locate(_guest!, _gd.SlotGuest - _guest!.Main.Start, Emit);
                    if (gd != null) { _gd = gd; _invalidTicks = 0; } else _invalidTicks = 0;
                }
                _holds!.Forget(); _life!.Forget(); _magic!.Forget(); _epona!.Forget(); _sight!.Forget(); _blocker!.ClearTarget();
                foreach (var c in Cheats) if (c.Enabled && !c.IsPlanned) c.SetState(CheatState.Waiting, "En attente des données du jeu (chargement)…");
                Where = "Chargement / écran titre";
                SetState(ConnectionState.Connected, "Connecté à Ocarina of Time — chargement");
                return false;
            }
            if (!_gdWasValid) Emit("Données de jeu de nouveau valides : reprise des cheats");
            _gdWasValid = true; _invalidTicks = 0;
            Where = "En jeu";
            SetState(ConnectionState.Connected, "Connecté à Ocarina of Time");

            var ctx = Ctx();
            if (DateTime.UtcNow >= _nextProbe)
            {
                _nextProbe = DateTime.UtcNow.AddSeconds(2);
                foreach (var c in Cheats)
                {
                    try
                    {
                        var (ok, info) = c.Probe(ctx); c.Compatible = ok;
                        c.Compatibility = info + (_modWarn.TryGetValue(c.Kind, out var w) ? $" · ⚠ mod Longshot actif sur le même effet : {w} (à désactiver dans Longshot pour utiliser ce cheat)" : "");
                    }
                    catch (Exception ex) { c.Compatible = false; c.Compatibility = ex.Message; }
                }
            }

            bool any = false;
            _holds!.Begin();
            foreach (var c in Cheats)
            {
                if (c.Enabled && !c.IsPlanned)
                {
                    any = true;
                    try
                    {
                        _holds.Owner = c.Kind;
                        c.Tick(ctx);
                        if (_holds.IsContested(c.Kind))
                            c.SetState(CheatState.Waiting, "Conflit : " + (_modWarn.TryGetValue(c.Kind, out var w) ? $"le mod Longshot « {w} »" : "un mod Longshot ou un autre outil")
                                + " écrit déjà cette valeur. Le trainer n'y touche plus ; désactivez ce mod pour utiliser le cheat.");
                        if (c.State == CheatState.Active) { if (_activeLastTick.Add(c.Id)) Emit($"{c.Name} : activé — {c.Status}"); }
                    }
                    catch (Exception ex) { c.MarkError(ex.Message); }
                }
                else
                {
                    if (_activeLastTick.Remove(c.Id))
                    {
                        try { c.Restore(ctx); Emit($"{c.Name} : désactivé"); } catch (Exception ex) { Emit($"{c.Name} : restauration incomplète ({ex.Message})"); }
                    }
                    c.MarkOff();
                }
            }
            _holds.End();
            return any;
        }
    }

    public void DisableAll()
    {
        foreach (var c in Cheats) c.Enabled = false;
        Emit("Tous les cheats désactivés");
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread.IsAlive) _thread.Join(3000);
        lock (_lock)
        {
            if (_gd != null && _mem != null && _mem.IsAlive)
            {
                var ctx = Ctx();
                foreach (var c in Cheats) if (_activeLastTick.Contains(c.Id)) try { c.Restore(ctx); } catch { }
                try { if (_gd.Refresh()) _holds?.ReleaseAll(); } catch { }
                try { _blocker?.Release(null); } catch { }
            }
            _mem?.Dispose();
        }
    }
}
