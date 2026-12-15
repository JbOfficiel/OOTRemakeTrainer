using Trainer.Core.Longshot;
using Trainer.Core.Memory;

namespace Trainer.Core.Cheats;

public enum CheatState { Off, Active, Waiting, Unsupported, Error, Planned }

/// <summary>How far a cheat has been proven on the real game.</summary>
public enum Proof { Verified, Unverified, None }

/// <summary>Everything a cheat works with during one tick.</summary>
public sealed class CheatContext
{
    public required GuestSpace Guest { get; init; }
    public required GameData Gd { get; init; }
    public required LifeLocator Life { get; init; }
    public required DamageBlocker Blocker { get; init; }
    public required MagicLocator Magic { get; init; }
    public required EponaLocator Epona { get; init; }
    public required PresenceLocator Presence { get; init; }
    public required MonsterSight Sight { get; init; }
    public required SmallKeys Keys { get; init; }
    public required ValueHolds Holds { get; init; }
    public required Action<string> Log { get; init; }
    public ProcessMemory Mem => Guest.Mem;

    public GdEntry? Int(string name) => Gd.Find(name, GdType.Int);
    public GdEntry? Int(string name, uint hash) => Gd.Find(name, hash, GdType.Int);
    public GdEntry? Bool(string name) => Gd.Find(name, GdType.Bool);
    public GdEntry? Float(string name) => Gd.Find(name, GdType.Float);
}

public abstract class Cheat
{
    public string Id => Kind;
    public abstract string Kind { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public virtual string Category => "Joueur";
    public virtual Proof Proof => Proof.Unverified;
    /// <summary>What was checked in game (shown in the UI).</summary>
    public virtual string ProofText => "";

    public bool Enabled { get; set; }
    public CheatState State { get; protected set; } = CheatState.Off;
    public string Status { get; protected set; } = "";
    public string Mechanism { get; protected set; } = "";
    public virtual bool IsPlanned => false;
    /// <summary>Compatibility with the running game, refreshed while connected even when the cheat is off.</summary>
    public string Compatibility { get; set; } = "";
    public bool? Compatible { get; set; }

    public virtual bool HasSlider => false;
    public virtual double SliderMin => 0;
    public virtual double SliderMax => 1;
    public virtual double SliderDefault => 1;
    public virtual string SliderLabel => "";
    public double SliderValue { get; set; } = 1;

    /// <summary>Called every tick while enabled. Must check its effect is in place and set State/Status.</summary>
    public abstract void Tick(CheatContext c);
    /// <summary>Checks, without writing anything, whether every value the cheat needs resolves on this build.</summary>
    public abstract (bool ok, string info) Probe(CheatContext c);
    public virtual void Restore(CheatContext? c) { }
    public virtual void Reset() { }

    public void SetState(CheatState s, string status) { State = s; Status = status; }
    public void MarkOff() => SetState(IsPlanned ? CheatState.Planned : CheatState.Off, "");
    public void MarkError(string msg) => SetState(CheatState.Error, msg);
}

/// <summary>A requested cheat whose game mechanism could not be established: listed, cannot be turned on, never pretends.</summary>
public sealed class PlannedCheat : Cheat
{
    readonly string _kind, _name, _desc, _cat;
    public PlannedCheat(string kind, string name, string desc, string research, string category)
    { _kind = kind; _name = name; _desc = desc; _cat = category; Mechanism = research; State = CheatState.Planned; }
    public override string Kind => _kind;
    public override string Name => _name;
    public override string Description => _desc;
    public override string Category => _cat;
    public override bool IsPlanned => true;
    public override Proof Proof => Proof.None;
    public override void Tick(CheatContext c) => SetState(CheatState.Planned, "Non disponible : aucun effet en jeu.");
    public override (bool ok, string info) Probe(CheatContext c) => (false, "mécanisme non identifié");
}

/// <summary>
/// Values held on behalf of cheats. A cheat asks for its values every tick; the trainer writes only when the game's value
/// differs. Values nobody asks for any more are released; those registered with a restore value are given back if the
/// game has not changed them meanwhile.
/// </summary>
public sealed class ValueHolds
{
    sealed class H
    {
        public ulong Addr; public byte[] Value = Array.Empty<byte>(); public byte[]? Restore; public bool Asked; public string Owner = "";
        // Conflict detection: corrections in the current window and the foreign values found each time.
        public DateTime WindowStart; public int Corrections; public readonly Dictionary<string, int> Foreign = new();
        public byte[]? Contested;   // foreign value another writer keeps putting back; null when not contested
    }
    readonly Dictionary<ulong, H> _h = new();
    readonly ProcessMemory _m;
    public ValueHolds(ProcessMemory m) { _m = m; }

    /// <summary>Corrections within <see cref="Window"/> after which a value is considered fought over, if most of them
    /// found the same foreign value (a timer counting down finds a different value each time and is not a conflict).</summary>
    public const int ConflictCorrections = 12;
    static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    /// <summary>Cheat currently ticking: holds created or asked now belong to it.</summary>
    public string Owner { get; set; } = "";
    /// <summary>Raised once when a value is found fought over: (owner, address, foreign value).</summary>
    public event Action<string, ulong, byte[]>? Conflict;
    /// <summary>Raised once when a contested value is left by the other writer and the trainer takes it back.</summary>
    public event Action<string, ulong>? ConflictEnded;

    public bool IsContested(string owner) => _h.Values.Any(h => h.Owner == owner && h.Asked && h.Contested != null);

    public void Begin() { foreach (var h in _h.Values) h.Asked = false; }

    /// <summary>Holds a value. Returns true when the game's value had to be corrected this tick.</summary>
    public bool Want(ulong addr, byte[] value, bool restoreOnRelease)
    {
        if (!_h.TryGetValue(addr, out var h))
        {
            h = new H { Addr = addr, Restore = restoreOnRelease ? _m.ReadBytes(addr, value.Length) : null };
            _h[addr] = h;
        }
        h.Asked = true; h.Value = value; h.Owner = Owner;
        var cur = _m.ReadBytes(addr, value.Length);
        if (cur == null) return false;
        if (h.Contested != null)
        {
            // Another writer (typically a Longshot cheat mod) holds this value: leave it alone until it stops, i.e. the
            // value moves away from what it kept writing.
            if (cur.AsSpan().SequenceEqual(h.Contested)) return false;
            h.Contested = null; h.Corrections = 0; h.Foreign.Clear(); h.WindowStart = DateTime.UtcNow;
            ConflictEnded?.Invoke(h.Owner, addr);
        }
        if (cur.AsSpan().SequenceEqual(value)) return false;

        var now = DateTime.UtcNow;
        if (now - h.WindowStart > Window) { h.WindowStart = now; h.Corrections = 0; h.Foreign.Clear(); }
        h.Corrections++;
        string key = Convert.ToHexString(cur);
        h.Foreign[key] = h.Foreign.GetValueOrDefault(key) + 1;
        if (h.Corrections >= ConflictCorrections && h.Foreign[key] * 10 >= h.Corrections * 8)
        {
            // Restore nothing and write nothing more: the other writer's value stays, the fight stops.
            h.Contested = cur;
            Conflict?.Invoke(h.Owner, addr, cur);
            return false;
        }
        _m.WriteBytes(addr, value);
        return true;
    }

    public bool WantInt(ulong addr, int v, bool restore = false) => Want(addr, BitConverter.GetBytes(v), restore);
    public bool WantFloat(ulong addr, float v, bool restore = false) => Want(addr, BitConverter.GetBytes(v), restore);

    public void End()
    {
        foreach (var h in _h.Values.Where(h => !h.Asked).ToList())
        {
            _h.Remove(h.Addr);
            if (h.Restore != null && h.Contested == null && _m.ReadBytes(h.Addr, h.Value.Length) is { } cur && cur.AsSpan().SequenceEqual(h.Value)) _m.WriteBytes(h.Addr, h.Restore);
        }
    }

    public void ReleaseAll() { foreach (var h in _h.Values) h.Asked = false; End(); }
    public void Forget() => _h.Clear();
}
