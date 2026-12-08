using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

public enum GdType { Bool = 0, Int = 2, Float = 4 }

/// <summary>A resolved GameData entry (flag) of the running game.</summary>
public sealed record GdEntry(string Name, uint Hash, GdType Type, int Index, ulong EntryHost)
{
    /// <summary>Host address of the current value.</summary>
    public ulong ValueHost => EntryHost + (Type == GdType.Bool ? 0x16UL : 0x1CUL);
}

/// <summary>
/// The game's GameData manager (Nintendo EPD design, same family as Tears of the Kingdom): every saved value of the game —
/// rupees, pouch stock, hearts, flags — is an entry found by the MurmurHash3 of its name. Entries are resolved the way the
/// game itself does it (hash table lookup), so they follow updates that move or add entries.
/// </summary>
public sealed class GameData
{
    // Layout of a type descriptor (0x60 bytes each, from mgr+0x08): +0 vtable, +8 count, +0x10 entries, +0x18 hash index,
    // +0x20 count, +0x24 bucket count. Entry sizes: Bool 0x18 (current value byte at +0x16), Int/Float 0x28 (current at +0x1C).
    const ulong DescBase = 0x08, DescSize = 0x60;
    static int Stride(GdType t) => t == GdType.Bool ? 0x18 : 0x28;

    /// <summary>Known location of the manager pointer for the analysed build (main + offset). Always validated; on
    /// another build the pointer is searched in the main module's data instead.</summary>
    public const ulong KnownSlotOffset = 0x4E842A8;

    readonly GuestSpace _g;
    public ulong SlotGuest { get; }
    public ulong Mgr { get; private set; }
    readonly Dictionary<GdType, (ulong ent, ulong idx, uint count, uint nb, ulong meta)> _desc = new();
    readonly Dictionary<(GdType, uint), GdEntry?> _cache = new();
    ProcessMemory M => _g.Mem;

    GameData(GuestSpace g, ulong slot) { _g = g; SlotGuest = slot; }

    /// <summary>Finds the manager: cached/known slot first, then a scan of the main module's data for a pointer to an
    /// object whose structure and contents match (the "PlayerStatus.Life" entry must resolve).</summary>
    public static GameData? Locate(GuestSpace g, ulong? cachedSlotOffset, Action<string> log)
    {
        var tried = new HashSet<ulong>();
        foreach (var off in new[] { cachedSlotOffset, (ulong?)KnownSlotOffset })
        {
            if (off is not { } o || !tried.Add(o)) continue;
            var gd = new GameData(g, g.Main.Start + o);
            if (gd.Refresh()) return gd;
        }
        log("Gestionnaire GameData introuvable à l'emplacement connu : recherche dans les données du module principal…");
        ulong from = g.Main.DataStart & ~7UL, to = g.Main.BssEnd;
        var buf = new byte[0x10000];
        for (ulong a = from; a < to; a += (ulong)buf.Length)
        {
            int n = (int)Math.Min((ulong)buf.Length, to - a);
            if (!M0(g).TryRead(g.H(a), buf.AsSpan(0, n))) continue;
            for (int i = 0; i + 8 <= n; i += 8)
            {
                ulong v = BitConverter.ToUInt64(buf, i);
                if (!g.InHeap(v)) continue;
                var gd = new GameData(g, a + (ulong)i);
                if (gd.Refresh()) { log($"Gestionnaire GameData retrouvé par analyse de structure : main+0x{a + (ulong)i - g.Main.Start:X}"); return gd; }
            }
        }
        return null;
    }
    static ProcessMemory M0(GuestSpace g) => g.Mem;

    /// <summary>Re-reads the manager pointer and its descriptors; drops resolved entries if anything moved. False when
    /// the structure no longer validates (save being loaded, game closing…).</summary>
    public bool Refresh()
    {
        if (!M.TryRead<ulong>(_g.H(SlotGuest), out var mgr) || !_g.InHeap(mgr)) return Fail();
        bool moved = mgr != Mgr;
        foreach (var t in new[] { GdType.Bool, GdType.Int, GdType.Float })
        {
            var d = M.ReadBytes(_g.H(mgr + DescBase + DescSize * (ulong)t), (int)DescSize);
            if (d == null) return Fail();
            ulong vt = BitConverter.ToUInt64(d, 0), ent = BitConverter.ToUInt64(d, 0x10), idx = BitConverter.ToUInt64(d, 0x18);
            uint cnt = BitConverter.ToUInt32(d, 0x20), nb = BitConverter.ToUInt32(d, 0x24);
            if (!_g.InImage(vt) || !_g.InHeap(ent) || !_g.InHeap(idx) || cnt == 0 || cnt > 200_000 || nb < cnt || nb > 1_000_000) return Fail();
            ulong meta = M.Read<ulong>(_g.H(ent + (ulong)Stride(t) * (cnt / 2)));
            if (!_g.InImage(meta) || M.Read<ulong>(_g.H(ent)) != meta) return Fail();
            if (!_desc.TryGetValue(t, out var old) || old.ent != ent || old.idx != idx || old.count != cnt || old.nb != nb) moved = true;
            _desc[t] = (ent, idx, cnt, nb, meta);
        }
        if (moved) { _cache.Clear(); Mgr = mgr; }
        // Final proof: the game's own key entries must resolve with sane values.
        var life = Find("PlayerStatus.Life", GdType.Int); var max = Find("PlayerStatus.MaxLife", GdType.Int);
        if (life == null || max == null) return Fail();
        int mx = M.Read<int>(max.ValueHost);
        if (mx < 0 || mx > 400) return Fail();
        return true;
    }

    bool Fail() { Mgr = 0; _cache.Clear(); _desc.Clear(); return false; }

    public bool IsValid => Mgr != 0;
    public uint CountOf(GdType t) => _desc.TryGetValue(t, out var d) ? d.count : 0;

    public GdEntry? Find(string name, GdType t) => Find(name, Murmur3.Hash(name), t);

    public GdEntry? Find(string name, uint hash, GdType t)
    {
        if (_cache.TryGetValue((t, hash), out var e)) return e;
        e = Lookup(name, hash, t);
        _cache[(t, hash)] = e;
        return e;
    }

    GdEntry? Lookup(string name, uint hash, GdType t)
    {
        if (!_desc.TryGetValue(t, out var d)) return null;
        var table = M.ReadBytes(_g.H(d.idx), (int)d.nb * 8);
        if (table == null) return null;
        uint slot = hash % d.nb;
        for (uint probe = 0; probe < d.nb; probe++, slot = (slot + 1) % d.nb)
        {
            uint h = BitConverter.ToUInt32(table, (int)slot * 8), ix = BitConverter.ToUInt32(table, (int)slot * 8 + 4);
            if (h == 0 && ix == 0) return null;
            if (h != hash) continue;
            if (ix >= d.count) return null;
            ulong entry = d.ent + (ulong)Stride(t) * ix;
            if (M.Read<ulong>(_g.H(entry)) != d.meta) return null;
            return new GdEntry(name, hash, t, (int)ix, _g.H(entry));
        }
        return null;
    }

    public int ReadInt(GdEntry e) => M.Read<int>(e.ValueHost);
    public float ReadFloat(GdEntry e) => M.Read<float>(e.ValueHost);
    public bool ReadBool(GdEntry e) => M.Read<byte>(e.ValueHost) != 0;
    public bool TryReadInt(GdEntry e, out int v) => M.TryRead(e.ValueHost, out v);
}
