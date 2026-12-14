using System.Runtime.InteropServices;
using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

/// <summary>
/// Finds Epona's carrot counter. It is not save data (no GameData entry): it lives in a horse component of the actor
/// system, one byte at +0x27C, followed by 0x00 0xFF. The game keeps one such component per horse of the scene (8 seen at
/// Hyrule Field); only the horse in use has carrots or its activity flag (+0x282) set.
/// A component is recognised by its vtable and by its parent's vtable (both in the main program), then by the bytes
/// around the counter, so nothing is written to an address that has not been checked this tick.
/// Found in game: holding this byte at 6 kept the six carrots on screen through seven accelerations in a row.
/// </summary>
public sealed class EponaLocator
{
    // Ocarina of Time 0400486024DEC000 v131072, Longshot build of Dec 2026: offsets from the main program's start.
    public const ulong HorseVtableOffset = 0x49A51E8;
    public const ulong ParentVtableOffset = 0x4C26670;
    public const int CounterOffset = 0x27C, FlagOffset = 0x282;
    public const byte MaxCarrots = 6;
    const int Chunk = 16 << 20;

    readonly GuestSpace _g;
    ulong _comp;                       // guest address of the selected component, 0 when none
    DateTime _nextScan = DateTime.MinValue;
    Task<(ulong comp, int seen)>? _scan;   // the heap is several GB: searched off the tick thread so other cheats never wait
    CancellationTokenSource _cts = new();

    public EponaLocator(GuestSpace g) { _g = g; }

    public ulong CounterHost { get; private set; }
    public string Info { get; private set; } = "";
    /// <summary>Number of horse components seen at the last scan (0: no horse loaded or unknown build).</summary>
    public int Seen { get; private set; }
    /// <summary>False until a first search has completed.</summary>
    public bool Searched { get; private set; }

    ulong HorseVt => _g.Main.Start + HorseVtableOffset;
    ulong ParentVt => _g.Main.Start + ParentVtableOffset;

    /// <summary>Validates the horse component in use. Returns false (and writes nothing) when it cannot be confirmed.</summary>
    public bool Validate()
    {
        CounterHost = 0;
        if (_comp != 0 && !(Check(_comp, out var c0, out var f0) && (c0 > 0 || f0 != 0))) _comp = 0;
        if (_comp == 0)
        {
            if (_scan is { IsCompleted: true } done)
            {
                _scan = null;
                if (done.IsCompletedSuccessfully) { Searched = true; Seen = done.Result.seen; _comp = done.Result.comp; }
                _nextScan = DateTime.UtcNow.AddSeconds(Seen > 0 ? 5 : 10);   // a search without any horse reads the whole heap (about 1 s)
            }
            else if (_scan == null && DateTime.UtcNow >= _nextScan)
            {
                var token = _cts.Token;
                _scan = Task.Run(() => Scan(token));
            }
            // The result may be a moment old: check the component again before giving its address.
            if (_comp == 0 || !Check(_comp, out _, out _)) { _comp = 0; return false; }
        }
        CounterHost = _g.H(_comp) + CounterOffset;
        Info = $"composant cheval 0x{_comp:X}+0x{CounterOffset:X} ({Seen} cheval(aux) dans la scène)";
        return true;
    }

    /// <summary>Checks the component's vtable, its parent's vtable and the bytes around the counter.</summary>
    bool Check(ulong comp, out byte count, out byte flag)
    {
        count = flag = 0;
        if (!_g.Mem.TryRead<ulong>(_g.H(comp), out var vt) || vt != HorseVt) return false;
        if (!_g.Mem.TryRead<ulong>(_g.H(comp + 8), out var parent) || !_g.InHeap(parent)) return false;
        if (!_g.Mem.TryRead<ulong>(_g.H(parent), out var pvt) || pvt != ParentVt) return false;
        var b = _g.Mem.ReadBytes(_g.H(comp) + CounterOffset, 8);
        if (b == null || b[0] > MaxCarrots || b[1] != 0 || b[2] != 0xFF) return false;
        count = b[0]; flag = b[FlagOffset - CounterOffset];
        return true;
    }

    /// <summary>
    /// Searches the heap for horse components and returns the one in use. The horse is not always in the same memory
    /// region as the player object (seen in game), so regions are searched from the nearest to the farthest.
    /// </summary>
    (ulong comp, int seen) Scan(CancellationToken token)
    {
        if (!_g.Mem.TryRead<ulong>(_g.H(_g.Main.Start + MagicLocator.KnownSlotOffset), out var player) || !_g.InHeap(player)) return (0, 0);
        ulong ph = _g.H(player), vt = HorseVt, best = 0; int active = 0, seen = 0;
        var regions = _g.Mem.Regions(_g.H(0x10_0000_0000), _g.H(0x20_0000_0000)).Where(r => r.IsReadWrite)
            .OrderBy(r => ph < r.Base ? r.Base - ph : ph >= r.Base + r.Size ? ph - (r.Base + r.Size) : 0).ToList();
        var buf = new byte[Chunk];
        foreach (var r in regions)
        {
            for (ulong a = r.Base; a < r.Base + r.Size; a += Chunk)
            {
                if (token.IsCancellationRequested) return (0, 0);
                int n = (int)Math.Min((ulong)Chunk, r.Base + r.Size - a);
                if (!_g.Mem.TryRead(a, buf.AsSpan(0, n))) continue;
                var q = MemoryMarshal.Cast<byte, ulong>(buf.AsSpan(0, n));
                for (int at = 0; ;)
                {
                    int i = q[at..].IndexOf(vt);
                    if (i < 0) break;
                    at += i + 1;
                    ulong comp = a + (ulong)(at - 1) * 8 - _g.Base;
                    if (!Check(comp, out var cnt, out var flag)) continue;
                    seen++;
                    if (cnt > 0 || flag != 0) { active++; best = comp; }
                }
            }
            if (active > 0) break;
        }
        return (active == 1 ? best : 0, seen);   // none or several in use: do not guess
    }

    public void Forget()
    {
        _comp = 0; CounterHost = 0; _nextScan = DateTime.MinValue; Searched = false; Seen = 0;
        if (_scan != null) { _cts.Cancel(); _cts = new(); _scan = null; }
    }
}
