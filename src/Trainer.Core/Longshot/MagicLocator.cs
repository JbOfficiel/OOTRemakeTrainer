using System.Buffers.Binary;

namespace Trainer.Core.Longshot;

/// <summary>
/// Finds Link's real magic value. GameData's « PlayerStatus.MP » is only a copy the game rebuilds from it, so writing the
/// copy has no lasting effect. The real value sits in the player object, in a block that names its two GameData entries by
/// hash: { i32 ? ; u32 hash("PlayerStatus.MP") ; u32 hash("PlayerStatus.MPMax") ; f32 ; i32 MP }. The field before the
/// hashes is not a reliable maximum (240 in one session, 0 in the next), so a block is accepted only when its value equals
/// GameData's copy, then kept while the same player object is in use.
/// The player object is reached through a global pointer of the main program; the block is found by its hashes, so the
/// exact offsets are never assumed.
/// </summary>
public sealed class MagicLocator
{
    public const ulong KnownSlotOffset = 0x4E94368;          // main + this → player object (Ocarina of Time 0400486024DEC000 v131072)
    static readonly uint HashMp = Murmur3.Hash("PlayerStatus.MP"), HashMax = Murmur3.Hash("PlayerStatus.MPMax");
    const int SearchSpan = 0x4000;

    readonly GuestSpace _g;
    ulong _obj; int _blockOff = -1;
    DateTime _nextScan = DateTime.MinValue;
    ulong? _slot;
    ulong _confirmedObj;

    public MagicLocator(GuestSpace g) { _g = g; }

    /// <summary>Host address of the real magic value, or 0 when it cannot be validated against GameData's maximum.</summary>
    public ulong ValueHost { get; private set; }
    public string Info { get; private set; } = "";

    public bool Validate(int gdMp, int gdMax)
    {
        ValueHost = 0;
        foreach (var slot in Slots())
        {
            if (!_g.Mem.TryRead<ulong>(_g.H(slot), out var ptr) || !_g.InHeap(ptr)) continue;
            if (ptr != _obj || _blockOff < 0) { _obj = ptr; _blockOff = FindBlock(ptr); }
            if (_blockOff < 0) continue;
            ulong blk = _g.H(ptr) + (ulong)_blockOff;           // start of the block (field before the hashes)
            if (!_g.Mem.TryRead<int>(blk + 0x10, out var mp) || mp < 0 || mp > gdMax) continue;
            if (_confirmedObj != ptr)
            {
                if (mp != gdMp) continue;                         // first sight: must match the game's own copy
                _confirmedObj = ptr;
            }
            _slot = slot;
            ValueHost = blk + 0x10;
            Info = $"objet du joueur 0x{ptr:X}+0x{_blockOff + 0x10:X} (bloc repéré par les hash de « PlayerStatus.MP/MPMax »)";
            return true;
        }
        return false;
    }

    IEnumerable<ulong> Slots()
    {
        if (_slot is { } s) yield return s;
        ulong known = _g.Main.Start + KnownSlotOffset;
        if (known != _slot) yield return known;
        // Other builds: scan the main program's data for a pointer to an object holding the block (rate-limited).
        if (DateTime.UtcNow < _nextScan) yield break;
        _nextScan = DateTime.UtcNow.AddSeconds(15);
        var m = _g.Main;
        for (ulong a = m.DataStart; a < m.BssEnd; a += 0x10000)
        {
            int n = (int)Math.Min(0x10000, m.BssEnd - a);
            var buf = _g.Mem.ReadBytes(_g.H(a), n);
            if (buf == null) continue;
            for (int i = 0; i + 8 <= n; i += 8)
            {
                ulong p = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(i));
                if (_g.InHeap(p) && FindBlockQuick(p)) yield return a + (ulong)i;
            }
        }
    }

    bool FindBlockQuick(ulong ptr)
    {
        // Cheap pre-check before a full search: the vtable-like first qword of the object must point into the image.
        return _g.Mem.TryRead<ulong>(_g.H(ptr), out var vt) && _g.InImage(vt) && FindBlock(ptr) >= 0;
    }

    int FindBlock(ulong ptr)
    {
        var buf = _g.Mem.ReadBytes(_g.H(ptr), SearchSpan);
        if (buf == null) return -1;
        for (int i = 4; i + 0x14 <= buf.Length; i += 4)
            if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i)) == HashMp && BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i + 4)) == HashMax)
                return i - 4;
        return -1;
    }

    public void Forget() { _obj = 0; _blockOff = -1; ValueHost = 0; _confirmedObj = 0; }
}
