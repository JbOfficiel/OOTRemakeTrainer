using System.Buffers.Binary;

namespace Trainer.Core.Longshot;

/// <summary>
/// Finds Link's identifier in the game's perception system (monsters, characters, Navi and many objects perceive other
/// actors by it). Read only.
/// Path: player slot → player object → player component → actor → component table → PerceptionEmitter → record. Nothing is
/// returned unless both emitter tables, the link back to the same actor and the channel types are the expected ones.
/// </summary>
public sealed class PresenceLocator
{
    public const ulong EmitterVtableOffset = 0x4B4D578, ReasonListVtableOffset = 0x4B4D6D8;
    static readonly (int off, uint type)[] Channels = { (0x64, 0x500), (0x7C, 0x500), (0x94, 0x100), (0xAC, 0x100), (0xC4, 0x400), (0xDC, 0x400) };

    readonly GuestSpace _g;
    readonly byte[] _rec = new byte[0x100];
    public PresenceLocator(GuestSpace g) { _g = g; }

    /// <summary>Link's perception id, valid after a successful <see cref="Validate"/>.</summary>
    public uint Id { get; private set; }
    /// <summary>Link is there but his emitter is not the known one (other game build).</summary>
    public bool Mismatch { get; private set; }

    public bool Validate()
    {
        Mismatch = false;
        if (!Ptr(_g.Main.Start + MagicLocator.KnownSlotOffset, out var obj) || !Ptr(obj - 0x18, out var comp) || !Ptr(comp + 0x18, out var actor)
            || !Ptr(actor + 0x270, out var table) || !Ptr(table + 0x328, out var em)) return false;
        if (!Is(em, _g.Main.Start + EmitterVtableOffset) || !Is(em + 0x20, _g.Main.Start + ReasonListVtableOffset) || !Is(em + 0x18, actor)) { Mismatch = true; return false; }
        if (!Ptr(em + 0x30, out var rec) || !_g.Mem.TryRead(_g.H(rec), _rec.AsSpan())) return false;
        foreach (var (off, type) in Channels)
            if (BinaryPrimitives.ReadUInt32LittleEndian(_rec.AsSpan(off)) != type) { Mismatch = true; return false; }
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(_rec.AsSpan(0x10));
        if (id is 0 or 0xFFFFFFFF) return false;
        Id = id;
        return true;
    }

    bool Ptr(ulong guest, out ulong value) => _g.Mem.TryRead<ulong>(_g.H(guest), out value) && _g.InHeap(value);
    bool Is(ulong guest, ulong expected) => _g.Mem.TryRead<ulong>(_g.H(guest), out var v) && v == expected;
}
