using System.Runtime.InteropServices;

namespace Trainer.Core.Longshot;

/// <summary>
/// Link's real hearts. GameData "PlayerStatus.Life" is only a copy the game rewrites every frame from the player's
/// status object, which holds the value in small bound-value objects laid out as { vtable, int value, uint name hash }:
/// one tagged with the hash of "PlayerStatus.Life", followed 0x10 bytes later by one tagged "PlayerStatus.MaxLife".
/// (Measured on nightly-1361: a hit from the Kokiri boulder lowers this value first; GameData follows.)
/// The pair is found by its name hashes, so it does not depend on any structure offset.
/// </summary>
public sealed class LifeLocator
{
    public static readonly uint LifeHash = Murmur3.Hash("PlayerStatus.Life");
    public static readonly uint MaxHash = Murmur3.Hash("PlayerStatus.MaxLife");

    readonly GuestSpace _g;
    public LifeLocator(GuestSpace g) { _g = g; }

    /// <summary>Host address of the Life holder (vtable), 0 when unknown.</summary>
    public ulong Holder { get; private set; }
    public ulong LifeHost => Holder + 8;
    public ulong MaxHost => Holder + 0x18;

    Task? _scan;
    DateTime _nextScan = DateTime.MinValue;
    public bool Scanning => _scan is { IsCompleted: false };
    public string LastScanInfo { get; private set; } = "";

    /// <summary>True when the cached holder still carries both name hashes and values equal to GameData's copy.</summary>
    public bool Validate(int gdLife, int gdMax)
    {
        if (Holder == 0) return false;
        if (Check(Holder, gdLife, gdMax, strictLife: false)) return true;
        Holder = 0;
        return false;
    }

    bool Check(ulong h, int gdLife, int gdMax, bool strictLife)
    {
        var b = _g.Mem.ReadBytes(h, 0x20);
        if (b == null) return false;
        ulong vt1 = BitConverter.ToUInt64(b, 0), vt2 = BitConverter.ToUInt64(b, 0x10);
        int life = BitConverter.ToInt32(b, 8), max = BitConverter.ToInt32(b, 0x18);
        return BitConverter.ToUInt32(b, 0xC) == LifeHash && BitConverter.ToUInt32(b, 0x1C) == MaxHash
               && vt1 == vt2 && _g.InImage(vt1) && max > 0 && max <= 400 && life >= -400 && life <= max
               && (!strictLife || (life == gdLife && max == gdMax));
    }

    /// <summary>Starts a background scan of the guest heap (a few seconds) unless one is running or ran recently.</summary>
    public void RequestScan(Func<(int life, int max)?> gdValues, Action<string> log)
    {
        if (Scanning || DateTime.UtcNow < _nextScan) return;
        _nextScan = DateTime.UtcNow.AddSeconds(5);
        _scan = Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var found = Scan(gdValues);
            LastScanInfo = found.Count switch
            {
                0 => $"porteur de vie introuvable ({sw.ElapsedMilliseconds} ms)",
                1 => $"porteur de vie trouvé en {sw.ElapsedMilliseconds} ms",
                _ => $"{found.Count} porteurs de vie candidats, aucun retenu ({sw.ElapsedMilliseconds} ms)",
            };
            if (found.Count == 1) Holder = found[0];
            log("Vie : " + LastScanInfo);
        });
    }

    List<ulong> Scan(Func<(int life, int max)?> gdValues)
    {
        var res = new List<ulong>();
        if (gdValues() is not { } v0) return res;
        var buf = new byte[0x400_0000];
        foreach (var r in _g.Mem.Regions(_g.H(0x10_0000_0000), _g.H(0x80_0000_0000)).ToList())
        {
            if (!r.IsReadWrite) continue;
            for (ulong off = 0; off < r.Size; off += (ulong)buf.Length)
            {
                int n = (int)Math.Min((ulong)buf.Length, r.Size - off) & ~7;
                if (n < 0x20 || !_g.Mem.TryRead(r.Base + off, buf.AsSpan(0, n))) continue;
                var u = MemoryMarshal.Cast<byte, uint>(buf.AsSpan(0, n));
                int i = 0;
                while (true)
                {
                    int k = u[i..].IndexOf(LifeHash);
                    if (k < 0) break;
                    i += k;
                    // holder starts 0xC before the hash; hash slot is the 2nd dword of an 8-byte pair
                    if ((i & 1) == 1 && i >= 3 && i + 4 < u.Length && u[i + 4] == MaxHash)
                    {
                        ulong h = r.Base + off + (ulong)(i - 3) * 4;
                        if (gdValues() is { } v && Check(h, v.life, v.max, strictLife: true)) res.Add(h);
                    }
                    i++;
                }
            }
        }
        return res;
    }

    public void Forget() { Holder = 0; _nextScan = DateTime.MinValue; }
}
