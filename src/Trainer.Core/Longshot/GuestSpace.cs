using System.Text;
using Trainer.Core.Memory;

namespace Trainer.Core.Longshot;

/// <summary>A Switch module (NSO) loaded in guest memory, as described by its MOD0 header.</summary>
public sealed record GuestModule(int Index, ulong Start, ulong DataStart, ulong BssEnd)
{
    public ulong Size => BssEnd - Start;
}

/// <summary>
/// Longshot runs the recompiled game against an emulated Switch address space: one large reservation in the host
/// process, where host address = base + guest address. This class finds that base and the game's modules from the
/// module headers themselves (no fixed address is trusted without checking it).
/// </summary>
public sealed class GuestSpace
{
    public const ulong DefaultBase = 0x1000_0000_0000;
    public const ulong ImageGuest = 0x8000_0000;     // Horizon loads the first module (rtld) here

    public ProcessMemory Mem { get; }
    public ulong Base { get; }
    public IReadOnlyList<GuestModule> Modules { get; }
    /// <summary>The game's own executable (second module, after rtld).</summary>
    public GuestModule Main { get; }

    GuestSpace(ProcessMemory m, ulong b, List<GuestModule> mods) { Mem = m; Base = b; Modules = mods; Main = mods[1]; }

    public ulong H(ulong guest) => Base + guest;

    public bool InImage(ulong guest) => guest >= Modules[0].Start && guest < Modules[^1].BssEnd;
    public bool InHeap(ulong guest) => guest >= 0x10_0000_0000 && guest < 0x80_0000_0000;

    /// <summary>Quick check used to pick the game process among Longshot's processes.</summary>
    public static bool LooksLikeGuest(ProcessMemory m) => ReadModule(m, DefaultBase, ImageGuest, 0) != null;

    public static GuestSpace? Locate(ProcessMemory m, Action<string> log)
    {
        foreach (var b in Candidates(m))
        {
            var mods = WalkModules(m, b);
            if (mods.Count >= 3) return new GuestSpace(m, b, mods);
        }
        return null;
    }

    static IEnumerable<ulong> Candidates(ProcessMemory m)
    {
        yield return DefaultBase;
        // Other Longshot builds may reserve the guest space elsewhere: any reservation large enough to hold the image.
        var seen = new HashSet<ulong> { DefaultBase };
        foreach (var r in m.Regions(0x1_0000_0000, 0x7FFF_0000_0000))
            if (r.AllocationBase != 0 && r.Base == r.AllocationBase && seen.Add(r.AllocationBase))
            {
                var probe = m.Query(r.AllocationBase + ImageGuest);
                if (probe is { IsCommitted: true } pr && pr.AllocationBase == r.AllocationBase) yield return r.AllocationBase;
            }
    }

    static List<GuestModule> WalkModules(ProcessMemory m, ulong b)
    {
        var list = new List<GuestModule>();
        ulong at = ImageGuest;
        for (int i = 0; i < 16; i++)
        {
            var mod = ReadModule(m, b, at, i);
            if (mod == null) break;
            list.Add(mod);
            at = (mod.BssEnd + 0xFFF) & ~0xFFFUL;
            // modules follow each other; tolerate a gap of a few pages
            ulong probe = at;
            for (int g = 0; g < 64 && ReadModule(m, b, probe, i + 1) == null; g++) probe += 0x1000;
            if (ReadModule(m, b, probe, i + 1) == null) break;
            at = probe;
        }
        return list;
    }

    static GuestModule? ReadModule(ProcessMemory m, ulong b, ulong guest, int index)
    {
        if (!m.TryRead<uint>(b + guest + 4, out var mod0Off) || mod0Off == 0 || mod0Off > 0x1000_0000 || (mod0Off & 3) != 0) return null;
        ulong mod0 = guest + mod0Off;
        var h = m.ReadBytes(b + mod0, 0x1C);
        if (h == null || Encoding.ASCII.GetString(h, 0, 4) != "MOD0") return null;
        int dyn = BitConverter.ToInt32(h, 4), bssEnd = BitConverter.ToInt32(h, 0xC);
        if (bssEnd <= 0) return null;
        return new GuestModule(index, guest, (ulong)((long)mod0 + dyn), (ulong)((long)mod0 + bssEnd));
    }
}
