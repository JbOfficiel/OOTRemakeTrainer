using System.Text;

namespace Trainer.Core.Longshot;

/// <summary>MurmurHash3 x86 32 bits, seed 0: the hash the game uses for its GameData flag names (and in progress.sav).</summary>
public static class Murmur3
{
    public static uint Hash(string name) => Hash(Encoding.UTF8.GetBytes(name));

    public static uint Hash(ReadOnlySpan<byte> data)
    {
        const uint c1 = 0xcc9e2d51, c2 = 0x1b873593;
        uint h = 0; int n = data.Length / 4;
        for (int i = 0; i < n; i++)
        {
            uint k = BitConverter.ToUInt32(data.Slice(i * 4, 4));
            k *= c1; k = (k << 15) | (k >> 17); k *= c2;
            h ^= k; h = (h << 13) | (h >> 19); h = h * 5 + 0xe6546b64;
        }
        var t = data[(n * 4)..]; uint kk = 0;
        if (t.Length >= 3) kk ^= (uint)t[2] << 16;
        if (t.Length >= 2) kk ^= (uint)t[1] << 8;
        if (t.Length >= 1) { kk ^= t[0]; kk *= c1; kk = (kk << 15) | (kk >> 17); kk *= c2; h ^= kk; }
        h ^= (uint)data.Length; h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16;
        return h;
    }
}
