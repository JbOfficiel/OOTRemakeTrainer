namespace Trainer.Core.Longshot;

/// <summary>
/// Finds the small key counter of the dungeon Link is in, the way the game's own "use a small key" action does it. Read only.
/// Path: scene manager slot → current scene → its component table, entry 0x1F (DungeonParam) → the dungeon's save record → its
/// member table, which gives the GameData entry of "SmallKeyNum" for that dungeon. The record is absent outside dungeons.
/// </summary>
public sealed class SmallKeys
{
    public const ulong SceneManagerSlotOffset = 0x4E97648, DungeonParamVtableOffset = 0x4BA0D00, RecordVtableOffset = 0x4C205F0;
    const uint CountMember = 0x1AF87831 /* MurmurHash3("SmallKeyNum") */, TotalMember = 0x642F7364 /* keys picked up since the start */;
    const uint ShownMember = 0x251D4C2A; // set by the game with the dungeon's first key; the key panel stays closed without it
    const uint MapMember = 0x58AEB8FB, CompassMember = 0xC7692E3F;
    const int ComponentIndex = 0x1F;

    readonly GuestSpace _g;
    public SmallKeys(GuestSpace g) { _g = g; }

    /// <summary>A scene is there but its structure is not the known one (other game build).</summary>
    public bool Mismatch { get; private set; }

    /// <summary>Counters of the current dungeon, or null when Link is not in one.</summary>
    public (GdEntry count, GdEntry total, GdEntry shown)? Find(GameData gd)
    {
        if (Record() is not { } rec) return null;
        if (Member(rec, CountMember) is not { } c || Member(rec, TotalMember) is not { } t || Member(rec, ShownMember) is not { } s) return null;
        var count = gd.Find("SmallKeyNum", c, GdType.Int); var total = gd.Find("SmallKeyNum (total)", t, GdType.Int); var shown = gd.Find("SmallKeyNum (affiché)", s, GdType.Bool);
        return count != null && total != null && shown != null ? (count, total, shown) : null;
    }

    /// <summary>"Map found" and "compass found" of the current dungeon (either may not exist), or null outside dungeons.</summary>
    public (GdEntry? map, GdEntry? compass)? FindMap(GameData gd)
    {
        if (Record() is not { } rec) return null;
        return (Member(rec, MapMember) is { } m ? gd.Find("Carte du donjon", m, GdType.Bool) : null,
                Member(rec, CompassMember) is { } c ? gd.Find("Boussole du donjon", c, GdType.Bool) : null);
    }

    /// <summary>Save record of the dungeon Link is in.</summary>
    ulong? Record()
    {
        Mismatch = false;
        if (!Ptr(_g.Main.Start + SceneManagerSlotOffset, out var mgr) || !Ptr(mgr + 0x1F0, out var scene)) return null;   // loading
        // The game flags a scene that is being replaced: its own code gets "no scene" then.
        if (!_g.Mem.TryRead<byte>(_g.H(mgr + 0x490), out var state) || (state & 0x20) != 0) return null;
        if (!_g.Mem.TryRead<int>(_g.H(scene + 0x50), out var n) || n <= ComponentIndex || n > 0x400) { Mismatch = true; return null; }
        if (!Ptr(scene + 0x58, out var comps)) { Mismatch = true; return null; }
        if (!Ptr(comps + ComponentIndex * 8, out var dungeon)) return null;
        if (!Is(dungeon, DungeonParamVtableOffset)) { Mismatch = true; return null; }
        if (!Ptr(dungeon + 0x268, out var rec)) return null;                                                             // not a dungeon
        if (!Is(rec, RecordVtableOffset)) { Mismatch = true; return null; }
        return rec;
    }

    /// <summary>The record's open-addressing table: {member hash, GameData hash}.</summary>
    uint? Member(ulong rec, uint hash)
    {
        if (!Ptr(rec + 8, out var table) || !_g.Mem.TryRead<uint>(_g.H(rec + 0x14), out var n) || n == 0 || n > 0x1000) return null;
        uint slot = hash % n;
        for (uint i = 0; i < n; i++, slot = (slot + 1) % n)
        {
            if (!_g.Mem.TryRead<ulong>(_g.H(table + 8UL * slot), out var e)) return null;
            if ((uint)e == hash) return (uint)(e >> 32) is var v && v != 0 ? v : null;
            if ((uint)e == 0) return null;
        }
        return null;
    }

    bool Ptr(ulong guest, out ulong value) => _g.Mem.TryRead<ulong>(_g.H(guest), out value) && _g.InHeap(value);
    bool Is(ulong guest, ulong mainOffset) => _g.Mem.TryRead<ulong>(_g.H(guest), out var v) && v == _g.Main.Start + mainOffset;
}
