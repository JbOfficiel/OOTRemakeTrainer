using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Trainer.Core.Longshot;

/// <summary>
/// Makes monsters ignore one perception id, through the game's own mechanism. Each PerceptionReceiver component holds a
/// list of ignored ids (the game fills it with « RegistIgnorePerceptionID ») which it checks before perceiving anyone.
/// Only monsters' receivers are changed: Navi, characters, doors and field objects keep perceiving Link.
/// Receiver layout: +0x18 actor, +0xB8 list head { last, first }, +0xC8 i32 count, +0xD0 first free node, +0xE0 i32
/// capacity (64), +0xE8 the 64 nodes of 0x18 bytes { u32 id ; previous ; next } (links point to node+8; a free node starts
/// with the address of the next free one). The whole block is read and checked before any change.
/// </summary>
public sealed class MonsterSight
{
    public const ulong ReceiverVtableOffset = 0x4B4D988;
    const int Capacity = 64, NodeSize = 0x18, Head = 0xB8, Count = 0xC8, Free = 0xD0, Cap = 0xE0, Nodes = 0xE8, BlockSize = Nodes + Capacity * NodeSize;
    const int Chunk = 16 << 20;
    const ulong Margin = 32 << 20;

    readonly GuestSpace _g;
    readonly byte[] _b = new byte[BlockSize];
    List<(ulong recv, ulong actor)> _monsters = new();
    readonly HashSet<ulong> _hidden = new();
    readonly Dictionary<ulong, uint> _applied = new();   // receiver → id added by the trainer
    List<(ulong from, ulong to)> _hot = new();           // where receivers were found: searched often, the rest rarely
    Task<(List<(ulong, ulong)> found, List<(ulong, ulong)> hot)>? _scan;
    CancellationTokenSource _cts = new();
    DateTime _nextScan = DateTime.MinValue, _nextFull = DateTime.MinValue, _nextPass = DateTime.MinValue;

    public MonsterSight(GuestSpace g) { _g = g; }

    /// <summary>False until a first search has completed.</summary>
    public bool Searched { get; private set; }
    /// <summary>Monsters currently ignoring the id.</summary>
    public int Hidden => _hidden.Count;

    ulong ReceiverVt => _g.Main.Start + ReceiverVtableOffset;

    /// <summary>Monsters, the castle soldiers, and every Gerudo (some that spot Link only have a number, not "Guard", in their
    /// name). Left alone: bosses and what runs their fights, Nabooru (story), and Poes, which vanish at once when they lose him (seen in game) and could no longer be hunted.</summary>
    public static bool IsMonster(string actor) =>
        actor.StartsWith("Enemy_", StringComparison.Ordinal) ? !actor.Contains("DungeonBoss") && !actor.Contains("MiddleBoss") && !actor.Contains("BattleManager") && !actor.StartsWith("Enemy_Poe", StringComparison.Ordinal)
        : actor.StartsWith("Npc_", StringComparison.Ordinal) && !actor.Contains("Nabooru") && (actor.Contains("Guard") || actor.Contains("Soldier") || actor.StartsWith("Npc_Gerudo_", StringComparison.Ordinal));

    /// <summary>Called every tick: adds <paramref name="id"/> to every loaded monster that does not ignore it yet.</summary>
    public void Hide(uint id)
    {
        var now = DateTime.UtcNow;
        if (_scan is { IsCompleted: true } done)
        {
            _scan = null; _nextScan = now.AddSeconds(1);
            if (done.IsCompletedSuccessfully)
            {
                Searched = true; _monsters = done.Result.found; _hot = done.Result.hot;
                var alive = _monsters.Select(m => m.recv).ToHashSet();
                _hidden.IntersectWith(alive);
                foreach (var r in _applied.Keys.Where(r => !alive.Contains(r)).ToList()) _applied.Remove(r);
            }
        }
        else if (_scan == null && now >= _nextScan) StartScan(now);

        if (now < _nextPass) return;
        _nextPass = now.AddMilliseconds(50);
        foreach (var (recv, actor) in _monsters)
        {
            if (_applied.TryGetValue(recv, out var old) && old != id) { Remove(recv, actor, old); _applied.Remove(recv); }
            if (!Read(recv, actor, id, out int node)) { _hidden.Remove(recv); continue; }
            if (node < 0) { if (!Add(recv, id)) { _hidden.Remove(recv); continue; } _applied[recv] = id; }
            _hidden.Add(recv);
        }
    }

    /// <summary>Removes the id from every loaded monster.</summary>
    public void Show(uint id)
    {
        if (_monsters.Count == 0) _monsters = Scan(null, CancellationToken.None).found;   // turned off just after a loading screen
        foreach (var (recv, actor) in _monsters)
        {
            if (_applied.TryGetValue(recv, out var old) && old != id) Remove(recv, actor, old);
            Remove(recv, actor, id);
        }
        Forget();
    }

    public void Forget()
    {
        _monsters = new(); _hidden.Clear(); _applied.Clear(); _hot = new(); Searched = false; _nextScan = _nextFull = _nextPass = DateTime.MinValue;
        if (_scan != null) { _cts.Cancel(); _cts = new(); _scan = null; }
    }

    // ------------------------------------------------------------------ ignore list
    ulong Q(int off) => BinaryPrimitives.ReadUInt64LittleEndian(_b.AsSpan(off));
    int I(int off) => BinaryPrimitives.ReadInt32LittleEndian(_b.AsSpan(off));

    /// <summary>Offset of the node a link points to, or -1 when it is not one of this receiver's nodes.</summary>
    static int NodeOf(ulong recv, ulong node)
    {
        ulong first = recv + Nodes;
        return node >= first && node < first + Capacity * NodeSize && (node - first) % NodeSize == 0 ? (int)(node - recv) : -1;
    }

    /// <summary>Reads the receiver and checks its whole list. <paramref name="node"/> is the offset of the id's node, or -1.</summary>
    bool Read(ulong recv, ulong actor, uint id, out int node)
    {
        node = -1;
        if (!_g.Mem.TryRead(_g.H(recv), _b.AsSpan()) || Q(0) != ReceiverVt || Q(0x18) != actor) return false;
        int count = I(Count);
        if (I(Cap) != Capacity || count < 0 || count > Capacity) return false;
        ulong head = recv + Head, prev = head, link = Q(Head + 8);
        int seen = 0;
        while (link != head)
        {
            int n = NodeOf(recv, link - 8);
            if (n < 0 || ++seen > count || Q(n + 8) != prev) return false;
            if ((uint)I(n) == id) node = n;
            prev = link; link = Q(n + 0x10);
        }
        return seen == count && Q(Head) == prev;
    }

    /// <summary>Appends the id, on the block just read by <see cref="Read"/>. The node is complete before it is linked, so the
    /// game, which walks the list forwards, sees either the old list or the new one.</summary>
    bool Add(ulong recv, uint id)
    {
        ulong node = Q(Free), head = recv + Head, last = Q(Head);
        int n = NodeOf(recv, node);
        if (n < 0 || I(Count) >= Capacity) return false;
        ulong nextFree = Q(n);
        if (nextFree != 0 && NodeOf(recv, nextFree) < 0) return false;
        var m = _g.Mem;
        Span<byte> data = stackalloc byte[NodeSize];
        BinaryPrimitives.WriteUInt64LittleEndian(data, id);
        BinaryPrimitives.WriteUInt64LittleEndian(data[8..], last);
        BinaryPrimitives.WriteUInt64LittleEndian(data[16..], head);
        return m.Write(_g.H(recv + Free), nextFree) && m.WriteBytes(_g.H(node), data)
            && m.Write(_g.H(last + 8), node + 8) && m.Write(_g.H(head), node + 8) && m.Write(_g.H(recv + Count), I(Count) + 1);
    }

    void Remove(ulong recv, ulong actor, uint id)
    {
        if (!Read(recv, actor, id, out int n) || n < 0) return;
        ulong node = recv + (ulong)n, prev = Q(n + 8), next = Q(n + 0x10);
        var m = _g.Mem;
        m.Write(_g.H(prev + 8), next); m.Write(_g.H(next), prev); m.Write(_g.H(recv + Count), I(Count) - 1);
        m.Write(_g.H(node), Q(Free)); m.Write(_g.H(recv + Free), node);
    }

    // ------------------------------------------------------------------ search
    void StartScan(DateTime now)
    {
        bool full = _hot.Count == 0 || now >= _nextFull;
        if (full) _nextFull = now.AddSeconds(30);
        var hot = full ? null : _hot; var token = _cts.Token;
        _scan = Task.Run(() => Scan(hot, token));
    }

    (List<(ulong recv, ulong actor)> found, List<(ulong, ulong)> hot) Scan(List<(ulong from, ulong to)>? only, CancellationToken token)
    {
        var found = new List<(ulong, ulong)>(); var hot = new List<(ulong, ulong)>();
        var buf = new byte[Chunk]; ulong vt = ReceiverVt;
        foreach (var r in _g.Mem.Regions(_g.H(0x10_0000_0000), _g.H(0x20_0000_0000)).Where(r => r.IsReadWrite).ToList())
        {
            var spans = only == null ? new List<(ulong from, ulong to)> { (r.Base, r.Base + r.Size) }
                : only.Select(o => (from: Math.Max(o.from, r.Base), to: Math.Min(o.to, r.Base + r.Size))).Where(o => o.from < o.to).ToList();
            ulong min = ulong.MaxValue, max = 0;
            foreach (var (from, to) in spans)
                for (ulong a = from; a < to; a += Chunk)
                {
                    token.ThrowIfCancellationRequested();
                    int len = (int)Math.Min((ulong)Chunk, to - a);
                    if (!_g.Mem.TryRead(a, buf.AsSpan(0, len))) continue;
                    var q = MemoryMarshal.Cast<byte, ulong>(buf.AsSpan(0, len));
                    for (int at = 0; ;)
                    {
                        int i = q[at..].IndexOf(vt);
                        if (i < 0) break;
                        at += i + 1;
                        ulong host = a + (ulong)(at - 1) * 8, recv = host - _g.Base;
                        if (Owner(recv) is not { } o) continue;
                        min = Math.Min(min, host); max = Math.Max(max, host);
                        if (IsMonster(o.name)) found.Add((recv, o.actor));
                    }
                }
            if (max != 0) hot.Add((Math.Max(r.Base, (min - Math.Min(min, Margin)) & ~7UL), Math.Min(r.Base + r.Size, max + Margin)));
        }
        return (found, hot);
    }

    /// <summary>Actor owning a receiver, checked both ways, and its name.</summary>
    (ulong actor, string name)? Owner(ulong recv)
    {
        if (!Ptr(recv + 0x18, out var actor) || !Ptr(actor + 0x270, out var table) || !Ptr(table + 0x330, out var back) || back != recv) return null;
        if (!_g.Mem.TryRead<ulong>(_g.H(actor + 0x20), out var np) || !(_g.InHeap(np) || _g.InImage(np))) return null;
        Span<byte> s = stackalloc byte[64];
        if (!_g.Mem.TryRead(_g.H(np), s)) return null;
        int end = s.IndexOf((byte)0);
        return (actor, Encoding.ASCII.GetString(end < 0 ? s : s[..end]));
    }

    bool Ptr(ulong guest, out ulong value) => _g.Mem.TryRead<ulong>(_g.H(guest), out value) && _g.InHeap(value);
}
