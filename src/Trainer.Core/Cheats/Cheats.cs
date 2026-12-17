using Trainer.Core.Longshot;

namespace Trainer.Core.Cheats;

/// <summary>Unnamed GameData entries (their names are not stored in the game): identified by hash, next to the
/// PlayerStatus entries, and checked against the container the player owns. They hold the current capacities.</summary>
static class Caps
{
    public const uint Arrow = 0x418DB791, Bomb = 0xE753508B, Nut = 0x735B00F7, Seed = 0xAE8CC742, Stick = 0x457616B0, Rupee = 0xE0010A50;
}

// ===================================================================== Vie
public sealed class LifeCheat : Cheat
{
    public override string Kind => "life";
    public override string Name => "Vie illimitée";
    public override string Description => "Les cœurs de Link sont maintenus pleins : chaque dégât est annulé aussitôt. Le nombre de réceptacles n'est jamais modifié.";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé : rocher de la Forêt Kokiri, 10 coups annulés, vie réelle restée à 12 (relevé toutes les 0,5 ms), HUD toujours plein.";
    public LifeCheat() { Mechanism = "Écriture des cœurs de Link (objet lié « PlayerStatus.Life », retrouvé par son hash) bloquée quand elle les ferait baisser ; valeur maintenue au maximum en secours"; }

    // Hearts seen full at this address on the previous tick, with the block in place: lower now means a hit got through.
    ulong _fullAt; int _fullMax;

    public override void Restore(CheatContext? c) { _fullAt = 0; c?.Blocker.Release(c.Log); }
    public override void Reset() => _fullAt = 0;

    public override (bool ok, string info) Probe(CheatContext c)
    {
        var max = c.Int("PlayerStatus.MaxLife");
        if (max == null) return (false, "entrée PlayerStatus.MaxLife absente");
        return c.Life.Holder != 0 ? (true, "porteur de vie localisé") : (true, c.Life.Scanning ? "recherche du porteur de vie…" : "porteur de vie localisé à l'activation");
    }

    public override void Tick(CheatContext c)
    {
        var le = c.Int("PlayerStatus.Life"); var me = c.Int("PlayerStatus.MaxLife");
        if (le == null || me == null) { SetState(CheatState.Unsupported, "Entrées de vie introuvables dans cette version du jeu."); return; }
        int gl = c.Gd.ReadInt(le), gm = c.Gd.ReadInt(me);
        if (!c.Life.Validate(gl, gm))
        {
            _fullAt = 0;
            c.Blocker.ClearTarget();
            c.Life.RequestScan(() => c.Gd.IsValid ? (c.Gd.ReadInt(le), c.Gd.ReadInt(me)) : null, c.Log);
            SetState(CheatState.Waiting, c.Life.Scanning ? "Recherche des cœurs de Link en mémoire…" : "En attente du joueur (menu, chargement ou cinématique).");
            return;
        }
        int max = c.Mem.Read<int>(c.Life.MaxHost);
        if (max <= 0) { SetState(CheatState.Waiting, "Maximum de vie non valide."); return; }
        bool blocked = c.Blocker.Want(c.Life.LifeHost, c.Log);
        if (blocked && _fullAt == c.Life.LifeHost && _fullMax == max && c.Mem.Read<int>(c.Life.LifeHost) < max) c.Blocker.Missed();
        bool corrected = c.Holds.WantInt(c.Life.LifeHost, max);
        (_fullAt, _fullMax) = blocked && !corrected ? (c.Life.LifeHost, max) : (0, 0);
        SetState(CheatState.Active, blocked ? $"Dégâts bloqués à la source — cœurs fixes à {max / 4.0:0.##} / {max / 4.0:0.##} · {c.Blocker.Blocked} coup(s) annulé(s)"
            : c.Blocker.Busy ? $"Cœurs maintenus à {max / 4.0:0.##} / {max / 4.0:0.##} — installation du blocage des dégâts…"
            : $"Cœurs maintenus à {max / 4.0:0.##} / {max / 4.0:0.##} (correction en quelques ms ; blocage à la source indisponible : {c.Blocker.LastError})");
    }
}

// ===================================================================== Rubis
public sealed class RupeeCheat : Cheat
{
    public override string Kind => "rupees";
    public override string Name => "Rubis illimités";
    public override string Description => "Les rubis restent au maximum de la bourse actuelle (agrandissements de bourse pris en compte automatiquement).";
    public override string Category => "Inventaire";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé : écriture de « PlayerStatus.CurrentRupee » conservée par le jeu et affichée.";
    public RupeeCheat() { Mechanism = "GameData « PlayerStatus.CurrentRupee » = capacité de bourse courante (entrée de capacité du jeu)"; }

    static readonly (string name, int cap)[] Wallets = { ("PouchData.Item_Wallet_Small.StockNum", 0), ("PouchData.Item_Wallet_Medium.StockNum", 0), ("PouchData.Item_Wallet_Large.StockNum", 0) };

    public override (bool ok, string info) Probe(CheatContext c)
    {
        var r = c.Int("PlayerStatus.CurrentRupee"); var cap = c.Int("(capacité bourse)", Caps.Rupee);
        if (r == null || cap == null) return (false, "entrées rubis/capacité absentes");
        return (true, $"bourse {c.Gd.ReadInt(cap)}");
    }

    public override void Tick(CheatContext c)
    {
        var r = c.Int("PlayerStatus.CurrentRupee"); var capE = c.Int("(capacité bourse)", Caps.Rupee);
        if (r == null || capE == null) { SetState(CheatState.Unsupported, "Entrées de rubis introuvables dans cette version du jeu."); return; }
        int cap = c.Gd.ReadInt(capE);
        bool hasWallet = Wallets.Any(w => c.Int(w.name) is { } e && c.Gd.ReadInt(e) > 0);
        if (cap <= 0 || cap > 99999 || !hasWallet) { SetState(CheatState.Waiting, "Aucune bourse valide détectée (menu ou chargement ?)."); return; }
        c.Holds.WantInt(r.ValueHost, cap);
        SetState(CheatState.Active, $"Rubis maintenus à {cap} (capacité de la bourse)");
    }
}

// ===================================================================== Magie
public sealed class MagicCheat : Cheat
{
    public override string Kind => "magic";
    public override string Name => "Magie illimitée";
    public override string Description => "La jauge de magie reste pleine. Rien ne se passe tant que Link n'a pas obtenu la magie (elle n'est jamais débloquée en avance).";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu : Feux de Din lancés à la suite, la jauge reste pleine (vraie jauge 240/240).";
    public MagicCheat() { Mechanism = "Vraie jauge de magie dans l'objet du joueur (bloc repéré par les hash de « PlayerStatus.MP » et « PlayerStatus.MPMax ») maintenue à « PlayerStatus.MPMax », seulement si MPMax > 0"; }

    public override (bool ok, string info) Probe(CheatContext c)
    {
        var mp = c.Int("PlayerStatus.MP"); var mx = c.Int("PlayerStatus.MPMax");
        if (mp == null || mx == null) return (false, "entrées de magie absentes");
        int m = c.Gd.ReadInt(mx);
        return (true, m > 0 ? $"jauge {m}" : "magie pas encore obtenue");
    }

    public override void Tick(CheatContext c)
    {
        var mp = c.Int("PlayerStatus.MP"); var mx = c.Int("PlayerStatus.MPMax");
        if (mp == null || mx == null) { SetState(CheatState.Unsupported, "Entrées de magie introuvables dans cette version du jeu."); return; }
        int m = c.Gd.ReadInt(mx);
        if (m <= 0 || m > 1000) { SetState(CheatState.Waiting, "Link n'a pas encore la magie : rien n'est modifié."); return; }
        // « PlayerStatus.MP » is only a copy rebuilt by the game: the real gauge is in the player object.
        if (!c.Magic.Validate(c.Gd.ReadInt(mp), m)) { SetState(CheatState.Waiting, "Jauge de magie du joueur pas encore retrouvée (chargement ?) : rien n'est modifié."); return; }
        c.Holds.WantInt(c.Magic.ValueHost, m);
        SetState(CheatState.Active, $"Magie maintenue à {m}");
    }
}

// ===================================================================== Munitions
public sealed class AmmoCheat : Cheat
{
    public override string Kind => "ammo";
    public override string Name => "Munitions illimitées";
    public override string Description => "Flèches, bombes, graines, bombchus, bâtons et noix Mojo restent au maximum du sac ou carquois actuel. Un objet que Link ne possède pas n'est jamais débloqué.";
    public override string Category => "Inventaire";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu : noix Mojo (20), bâtons (10), graines du lance-pierre (30), flèches (30), bombes et missiles teigneux (50, après consommation).";
    public AmmoCheat() { Mechanism = "GameData « PouchData.Item_*.StockNum » = capacité courante du jeu, uniquement si le contenant est possédé"; }

    sealed record Ammo(string Label, string Stock, uint Cap, string[] Containers);
    static readonly Ammo[] List =
    {
        new("bâtons", "PouchData.Item_DekuStick.StockNum", Caps.Stick, new[] { "PouchData.Item_StickBag_Small.StockNum", "PouchData.Item_StickBag_Medium.StockNum", "PouchData.Item_StickBag_Large.StockNum" }),
        new("noix", "PouchData.Item_DekuNut.StockNum", Caps.Nut, new[] { "PouchData.Item_NutBag_Small.StockNum", "PouchData.Item_NutBag_Medium.StockNum", "PouchData.Item_NutBag_Large.StockNum" }),
        new("graines", "PouchData.Item_DekuSeed.StockNum", Caps.Seed, new[] { "PouchData.Item_BulletBag_Small.StockNum", "PouchData.Item_BulletBag_Medium.StockNum", "PouchData.Item_BulletBag_Large.StockNum" }),
        new("flèches", "PouchData.Item_Arrow_Normal.StockNum", Caps.Arrow, new[] { "PouchData.Item_Quiver_Small.StockNum", "PouchData.Item_Quiver_Medium.StockNum", "PouchData.Item_Quiver_Large.StockNum" }),
        new("bombes", "PouchData.Item_Bomb.StockNum", Caps.Bomb, new[] { "PouchData.Item_BombBag_Small.StockNum", "PouchData.Item_BombBag_Medium.StockNum", "PouchData.Item_BombBag_Large.StockNum" }),
    };
    const string Chu = "PouchData.Item_Bombchu.StockNum";
    const int ChuMax = 50;
    bool _chuOwned;

    public override void Reset() => _chuOwned = false;

    public override (bool ok, string info) Probe(CheatContext c)
    {
        int found = List.Count(a => c.Int(a.Stock) != null && c.Int("(capacité)", a.Cap) != null);
        return found == List.Length && c.Int(Chu) != null ? (true, "6 munitions résolues") : (found > 0, $"{found}/{List.Length + 1} munitions résolues");
    }

    public override void Tick(CheatContext c)
    {
        var held = new List<string>(); var missing = new List<string>();
        foreach (var a in List)
        {
            var s = c.Int(a.Stock); var ce = c.Int("(capacité " + a.Label + ")", a.Cap);
            if (s == null || ce == null) { missing.Add(a.Label); continue; }
            int cap = c.Gd.ReadInt(ce);
            bool owned = a.Containers.Any(n => c.Int(n) is { } e && c.Gd.ReadInt(e) > 0);
            if (!owned || cap <= 0 || cap > 999) continue;           // never unlock an item the player doesn't have
            c.Holds.WantInt(s.ValueHost, cap);
            held.Add($"{a.Label} {cap}");
        }
        var chu = c.Int(Chu);
        if (chu != null)
        {
            int v = c.Gd.ReadInt(chu);
            if (v > 0) _chuOwned = true;
            if (c.Bool("IsGet.Item_Bombchu") is { } g && c.Gd.ReadBool(g)) _chuOwned = true;
            if (_chuOwned) { c.Holds.WantInt(chu.ValueHost, ChuMax); held.Add($"bombchus {ChuMax}"); }
        }
        else missing.Add("bombchus");
        if (held.Count == 0) SetState(missing.Count == List.Length + 1 ? CheatState.Unsupported : CheatState.Waiting, missing.Count > 0 ? "Entrées introuvables : " + string.Join(", ", missing) : "Aucune munition possédée pour l'instant.");
        else SetState(CheatState.Active, "Maintenu : " + string.Join(", ", held) + (missing.Count > 0 ? " · introuvable : " + string.Join(", ", missing) : ""));
    }
}

// ===================================================================== Skulltulas
public sealed class SkulltulaCheat : Cheat
{
    public override string Kind => "skulltulas";
    public override string Name => "100 Skulltulas d'or";
    public override string Description => "Le compteur de Skulltulas d'or passe à 100 : les récompenses de la Maison des Skulltulas (Cocorico) se réclament normalement auprès de la famille. Le compteur d'origine est rendu à la désactivation.";
    public override string Category => "Progression";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu : compteur à 100, Skulltula d'or affichée « 100 » dans Collection, récompenses obtenues à la Maison des Skulltulas.";
    public SkulltulaCheat() { Mechanism = "GameData « PouchData.Item_Token_Gold.StockNum » = 100 et « IsGet.Item_Token_Gold » vrai (affichage dans Collection) ; état d'origine rendu à l'arrêt, Skulltulas ramassées entre-temps comprises"; }

    const string Stock = "PouchData.Item_Token_Gold.StockNum", Got = "IsGet.Item_Token_Gold";
    int? _orig; bool _origGot; int _picked;

    public override void Reset() { _orig = null; _picked = 0; }

    public override (bool ok, string info) Probe(CheatContext c)
        => c.Int(Stock) is { } e && c.Bool(Got) != null ? (true, $"{c.Gd.ReadInt(e)} jetons") : (false, "compteur de jetons absent");

    public override void Tick(CheatContext c)
    {
        var e = c.Int(Stock); var g = c.Bool(Got);
        if (e == null || g == null) { SetState(CheatState.Unsupported, "Compteur de Skulltulas introuvable dans cette version du jeu."); return; }
        int v = c.Gd.ReadInt(e);
        if (v < 0 || v > 1000) { SetState(CheatState.Waiting, "Valeur du compteur non valide (chargement ?)."); return; }
        // While the cheat holds 100, only the game itself can put back a lower value: a save being loaded (or the title
        // screen's blank data being replaced). That value is the player's real count, so it becomes the one given back.
        if (_orig == null || v < 100) { _orig = v; _origGot = c.Gd.ReadBool(g); _picked = 0; }
        else if (v > 100) _picked += v - 100;           // the game added a real token on top of the held 100
        c.Holds.WantInt(e.ValueHost, 100);
        c.Holds.Want(g.ValueHost, new byte[] { 1 }, false);
        SetState(CheatState.Active, "Compteur de Skulltulas d'or à 100" + (_picked > 0 ? $" · {_picked} vraie(s) ramassée(s), conservée(s) à l'arrêt" : ""));
    }

    public override void Restore(CheatContext? c)
    {
        if (c == null || _orig == null) return;
        var e = c.Int(Stock); var g = c.Bool(Got);
        if (e != null && c.Gd.ReadInt(e) == 100)
        {
            int back = Math.Min(100, _orig.Value + _picked);
            c.Mem.WriteBytes(e.ValueHost, BitConverter.GetBytes(back));
            if (g != null) c.Mem.WriteBytes(g.ValueHost, new byte[] { (byte)(_origGot || back > 0 ? 1 : 0) });
            c.Log($"100 Skulltulas d'or : compteur rendu à {back}" + (_picked > 0 ? $" ({_orig} d'origine + {_picked} ramassée(s))" : ""));
        }
        _orig = null; _picked = 0;
    }
}

// ===================================================================== Chronos
public sealed class TimerCheat : Cheat
{
    public override string Kind => "timers";
    public override string Name => "Temps illimité";
    public override string Description => "Les comptes à rebours des mini-jeux et épreuves chronométrées s'arrêtent. Les chronos qui comptent vers le haut (records), l'horloge du jeu et les animations ne sont pas touchés.";
    public override string Category => "Monde";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu : chrono du mini-jeu des cocottes et chrono de plongée du Domaine Zora (écaille) figés, sans aucun mod Longshot chargé.";
    public TimerCheat() { Mechanism = "GameData « MiniGame_TimerValue » figé tant que « MiniGame_IsTimerCountDown » et « MiniGame_IsTimerCounting » sont vrais"; }

    float? _frozen;
    public override void Reset() => _frozen = null;

    public override (bool ok, string info) Probe(CheatContext c)
        => c.Float("MiniGame_TimerValue") != null && c.Bool("MiniGame_IsTimerCountDown") != null && c.Bool("MiniGame_IsTimerCounting") != null ? (true, "chrono de mini-jeu résolu") : (false, "entrées de chrono absentes");

    public override void Tick(CheatContext c)
    {
        var val = c.Float("MiniGame_TimerValue"); var down = c.Bool("MiniGame_IsTimerCountDown"); var run = c.Bool("MiniGame_IsTimerCounting");
        if (val == null || down == null || run == null) { SetState(CheatState.Unsupported, "Entrées de chrono introuvables dans cette version du jeu."); return; }
        if (!c.Gd.ReadBool(down) || !c.Gd.ReadBool(run)) { _frozen = null; SetState(CheatState.Waiting, "Aucun compte à rebours en cours."); return; }
        float v = c.Gd.ReadFloat(val);
        if (float.IsNaN(v) || v < 0 || v > 36000) { SetState(CheatState.Waiting, "Valeur de chrono non valide."); return; }
        _frozen ??= v;
        c.Holds.WantFloat(val.ValueHost, _frozen.Value);
        SetState(CheatState.Active, $"Compte à rebours figé à {_frozen.Value:0.0}");
    }
}

// ===================================================================== Carottes d'Épona
public sealed class EponaCheat : Cheat
{
    public override string Kind => "epona";
    public override string Name => "Carottes d'Épona illimitées";
    public override string Description => "Les carottes (accélérations) d'Épona ne s'épuisent plus. Rien n'est modifié tant que Link ne monte pas un cheval.";
    public override string Category => "Monde";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu (plaine d'Hyrule) : compteur maintenu à 6, les six carottes restent affichées après sept accélérations d'affilée.";
    public EponaCheat() { Mechanism = "Compteur de carottes du composant « cheval » en cours d'utilisation (repéré par sa table virtuelle et celle de son acteur) maintenu à 6"; }

    public override (bool ok, string info) Probe(CheatContext c) => (true, "compteur recherché quand Link est à cheval");

    public override void Tick(CheatContext c)
    {
        if (!c.Epona.Validate())
        {
            SetState(CheatState.Waiting, !c.Epona.Searched ? "Recherche du cheval…" : c.Epona.Seen > 0 ? "Aucun cheval monté : rien n'est modifié." : "Pas de cheval dans la zone : rien n'est modifié.");
            return;
        }
        c.Holds.Want(c.Epona.CounterHost, new[] { EponaLocator.MaxCarrots }, false);
        SetState(CheatState.Active, $"Carottes maintenues à {EponaLocator.MaxCarrots}");
    }
}
// ===================================================================== Invisibilité
public sealed class InvisibilityCheat : Cheat
{
    public override string Kind => "invisible";
    public override string Name => "Invisibilité";
    public override string Description => "Les monstres et les gardes ne remarquent plus Link, qui reste visible à l'écran. Navi, les personnages et les objets réagissent normalement. Les boss, les Poes et Nabooru voient toujours Link. Les squelettes de la plaine, qui ne trouvent personne, retournent vite sous terre.";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu (plaine d'Hyrule, Link adulte) : les monstres ignorent Link, Navi le suit, les murets et leurs âmes fonctionnent. Link enfant : les gardes du château ne le voient plus. Les Gerudos de la forteresse non plus, gardes ou non. Les soldats et les Gerudos répondent normalement quand on leur parle.";
    public InvisibilityCheat() { Mechanism = "Link ajouté à la liste « à ignorer » que le jeu tient pour chaque monstre et chaque garde (composant « PerceptionReceiver »), retiré à la désactivation"; }

    public override (bool ok, string info) Probe(CheatContext c) =>
        c.Presence.Validate() ? (true, "présence de Link retrouvée") : c.Presence.Mismatch ? (false, "structure de détection différente dans cette version du jeu") : (true, "recherchée quand Link est en jeu");

    public override void Tick(CheatContext c)
    {
        if (!c.Presence.Validate())
        {
            if (c.Presence.Mismatch) SetState(CheatState.Unsupported, "Structure de détection inconnue dans cette version du jeu : rien n'est modifié.");
            else SetState(CheatState.Waiting, "Link pas encore en jeu : rien n'est modifié.");
            return;
        }
        c.Sight.Hide(c.Presence.Id);
        if (!c.Sight.Searched) SetState(CheatState.Waiting, "Recherche des monstres…");
        else SetState(CheatState.Active, c.Sight.Hidden == 0 ? "Aucun monstre chargé ici" : $"Link caché à {c.Sight.Hidden} monstre(s) chargé(s)");
    }

    public override void Restore(CheatContext? c) { if (c != null && c.Presence.Validate()) c.Sight.Show(c.Presence.Id); }
}

// ===================================================================== Petites clés
public sealed class SmallKeyCheat : Cheat
{
    public const int Held = 9;
    public override string Kind => "keys";
    public override string Name => "Petites clés illimitées";
    public override string Description => "Dans un temple ou un donjon, Link a toujours 9 petites clés : chaque porte verrouillée s'ouvre. La clé du boss n'est pas donnée. Hors donjon, rien n'est modifié ; en sortant ou en désactivant, le vrai nombre de clés est rendu.";
    public override string Category => "Progression";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu (Temple de la Forêt) : deux portes verrouillées ouvertes, toujours 9 clés ensuite, nombre affiché à l'écran, vrai compteur rendu à la désactivation et en sortant du temple. Temple du Feu : 9 clés maintenues, 8 vraies clés comptées et rendues à la sortie. Autres donjons essayés : même résultat.";
    public SmallKeyCheat() { Mechanism = "GameData « SmallKeyNum » du donjon où se trouve Link, retrouvé comme le fait le jeu quand une clé est utilisée ; maintenu à 9, avec l'affichage du nombre de clés"; }

    GdEntry? _count, _total, _shown; int _orig, _totalAtStart; bool _origShown;

    public override void Reset() { _count = _total = _shown = null; }

    public override (bool ok, string info) Probe(CheatContext c)
    {
        if (c.Keys.Find(c.Gd) is { } k) return (true, $"{c.Gd.ReadInt(k.count)} petite(s) clé(s) dans ce donjon");
        return c.Keys.Mismatch ? (false, "structure des donjons différente dans cette version du jeu") : (true, "pas dans un donjon");
    }

    public override void Tick(CheatContext c)
    {
        var k = c.Keys.Find(c.Gd);
        if (k == null)
        {
            GiveBack(c);
            if (c.Keys.Mismatch) SetState(CheatState.Unsupported, "Donjon non reconnu dans cette version du jeu : rien n'est écrit.");
            else SetState(CheatState.Waiting, "En attente : Link n'est pas dans un donjon.");
            return;
        }
        var (count, total, shown) = k.Value;
        if (_count != null && _count.ValueHost != count.ValueHost) GiveBack(c);
        int v = c.Gd.ReadInt(count), t = c.Gd.ReadInt(total);
        if (v < 0 || v > 99 || t < 0 || t > 99) { SetState(CheatState.Waiting, "Nombre de clés non valide (chargement ?)."); return; }
        // While 9 is held the game only ever takes one key at a time: a lower value is a save that has just been loaded.
        if (_count == null || v < Held - 1 || t < _totalAtStart) { _count = count; _total = total; _shown = shown; _orig = v; _totalAtStart = t; _origShown = c.Gd.ReadBool(shown); }
        c.Holds.WantInt(count.ValueHost, Held);
        c.Holds.Want(shown.ValueHost, new byte[] { 1 }, false);      // without it the game keeps the key panel closed
        SetState(CheatState.Active, $"{Held} petites clés dans ce donjon");
    }

    public override void Restore(CheatContext? c) { if (c != null) GiveBack(c); Reset(); }

    /// <summary>Gives back the real count: the keys Link had, plus those picked up since. Doors opened meanwhile are free.</summary>
    void GiveBack(CheatContext c)
    {
        if (_count == null || _total == null || _shown == null) return;
        if (c.Gd.TryReadInt(_count, out int v) && v == Held && c.Gd.TryReadInt(_total, out int t))
        {
            int picked = Math.Max(0, t - _totalAtStart), back = Math.Clamp(_orig + picked, 0, Held);
            c.Mem.WriteBytes(_count.ValueHost, BitConverter.GetBytes(back));
            c.Mem.WriteBytes(_shown.ValueHost, new byte[] { (byte)(_origShown || picked > 0 ? 1 : 0) });
            c.Log($"Petites clés : compteur du donjon rendu à {back}");
        }
        Reset();
    }
}

// ===================================================================== Carte et boussole
public sealed class DungeonMapCheat : Cheat
{
    public override string Kind => "dungeonmap";
    public override string Name => "Carte et boussole des donjons";
    public override string Description => "Dans un temple ou un donjon, Link reçoit la carte et la boussole sans ouvrir leurs coffres. Elles restent acquises pour ce donjon, même après la désactivation. Les coffres restent à leur place et peuvent toujours être ouverts.";
    public override string Category => "Progression";
    public override Proof Proof => Proof.Verified;
    public override string ProofText => "Testé en jeu (Temple du Feu, Temple de l'Eau) : carte et boussole obtenues. Autres donjons essayés : même résultat.";
    public DungeonMapCheat() { Mechanism = "GameData « carte trouvée » et « boussole trouvée » du donjon où se trouve Link, les deux cases que le jeu coche à l'ouverture des coffres"; }

    // Never taken back: the game skips its own write when the entry is already set, so a chest really opened meanwhile could
    // not be told apart and the player would lose an item found for good.

    public override (bool ok, string info) Probe(CheatContext c)
    {
        if (c.Keys.FindMap(c.Gd) is { } d)
            return d.map == null && d.compass == null ? (true, "ni carte ni boussole dans ce lieu") : (true, "carte et boussole de ce donjon retrouvées");
        return c.Keys.Mismatch ? (false, "structure des donjons différente dans cette version du jeu") : (true, "pas dans un donjon");
    }

    public override void Tick(CheatContext c)
    {
        if (c.Keys.FindMap(c.Gd) is not { } d)
        {
            if (c.Keys.Mismatch) SetState(CheatState.Unsupported, "Donjon non reconnu dans cette version du jeu : rien n'est écrit.");
            else SetState(CheatState.Waiting, "En attente : Link n'est pas dans un donjon.");
            return;
        }
        if (d.map == null && d.compass == null) { SetState(CheatState.Waiting, "Pas de carte ni de boussole dans ce lieu."); return; }
        foreach (var e in new[] { d.map, d.compass }.OfType<GdEntry>()) c.Holds.Want(e.ValueHost, new byte[] { 1 }, false);
        SetState(CheatState.Active, d.map == null ? "Boussole de ce donjon" : d.compass == null ? "Carte de ce donjon" : "Carte et boussole de ce donjon");
    }
}
