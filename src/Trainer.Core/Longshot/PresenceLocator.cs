using System.Buffers.Binary;

namespace Trainer.Core.Longshot;

/// <summary>
/// Finds what Link « emits » in the game's perception system. Every perceivable actor owns a PerceptionEmitter component
/// whose record holds three permanent channels, each with a base and a current strength { u32 type ; f32 strength }, plus
/// short-lived one-shot emissions. Receivers (monsters, characters, Navi) ignore a channel whose strength is 0.
/// Measured in game: with channels 0x500 and 0x100 at 0 monsters no longer notice Link and Navi still follows him; with
/// channel 0x400 at 0 Navi loses him, so that channel is never touched.
/// Path: player slot → player object → player component → actor → component table → emitter → record. Nothing is returned
/// unless both emitter tables, the link back to the same actor and all six channel types are the expected ones.
/// </summary>
public sealed class PresenceLocator
{
    public const ulong EmitterVtableOffset = 0x4B4D578, ReasonListVtableOffset = 0x4B4D6D8;
    /// <summary>Strengths to hold at 0 (offsets in the record).</summary>
    public static readonly int[] Hidden = { 0x68, 0x80, 0x98, 0xB0 };
    /// <summary>One-shot emissions: 0 at rest, set by the game for an event.</summary>
    public static readonly int[] OneShot = { 0x12C, 0x19C };
    static readonly (int off, uint type)[] Channels = { (0x64, 0x500), (0x7C, 0x500), (0x94, 0x100), (0xAC, 0x100), (0xC4, 0x400), (0xDC, 0x400) };
    const int RecordSize = 0x1A0;

    readonly GuestSpace _g;
    readonly byte[] _rec = new byte[RecordSize];
    public PresenceLocator(GuestSpace g) { _g = g; }

    /// <summary>Host address of the validated record, or 0.</summary>
    public ulong RecordHost { get; private set; }
    /// <summary>Link is there but his emitter is not the known one (other game build).</summary>
    public bool Mismatch { get; private set; }

    public bool Validate()
    {
        RecordHost = 0; Mismatch = false;
        if (!Ptr(_g.Main.Start + MagicLocator.KnownSlotOffset, out var obj) || !Ptr(obj - 0x18, out var comp) || !Ptr(comp + 0x18, out var actor)
            || !Ptr(actor + 0x270, out var table) || !Ptr(table + 0x328, out var em)) return false;
        if (!Is(em, _g.Main.Start + EmitterVtableOffset) || !Is(em + 0x20, _g.Main.Start + ReasonListVtableOffset) || !Is(em + 0x18, actor)) { Mismatch = true; return false; }
        if (!Ptr(em + 0x30, out var rec) || !_g.Mem.TryRead(_g.H(rec), _rec.AsSpan())) return false;
        foreach (var (off, type) in Channels)
        {
            float s = Strength(off + 4);
            if (BinaryPrimitives.ReadUInt32LittleEndian(_rec.AsSpan(off)) != type || !(s >= 0 && s <= 100)) { Mismatch = true; return false; }
        }
        RecordHost = _g.H(rec);
        return true;
    }

    /// <summary>Strength read by the last successful <see cref="Validate"/>.</summary>
    public float Strength(int off) => BinaryPrimitives.ReadSingleLittleEndian(_rec.AsSpan(off));

    bool Ptr(ulong guest, out ulong value) => _g.Mem.TryRead<ulong>(_g.H(guest), out value) && _g.InHeap(value);
    bool Is(ulong guest, ulong expected) => _g.Mem.TryRead<ulong>(_g.H(guest), out var v) && v == expected;
}
