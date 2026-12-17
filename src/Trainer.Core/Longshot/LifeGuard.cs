using System.Runtime.InteropServices;
using Iced.Intel;
using Trainer.Core.Memory;
using static Iced.Intel.AssemblerRegisters;

namespace Trainer.Core.Longshot;

/// <summary>
/// Blocks damage at the source so Link's hearts never move.
///
/// Every change of a bound game value goes through one atomic compare-and-swap in Longshot's recompiled code
/// (guest <c>cas</c> → host <c>lock cmpxchg [base+index], reg32</c>); the game runs it every frame for Link's hearts.
/// The trainer finds that instruction on the running build by itself: a hardware write breakpoint is armed for about a
/// second on Link's heart value. Since nightly-1648 other copies of the same code also write it now and then (while a save
/// loads, for instance), so the one that writes every frame is kept, and checked (it must be a locked 32-bit cmpxchg).
/// The result is cached per Longshot build. The instruction is then redirected, in memory only, to a small routine that
/// keeps the current value when — and only when — the target is Link's hearts and the new value is lower.
/// Every other value (enemies, healing, other data) goes through unchanged. The original bytes are put back when the
/// cheat is turned off or the trainer closes; nothing is ever written to Longshot's files.
/// </summary>
public sealed class LifeGuard
{
    readonly ProcessMemory _m;
    public ulong Site { get; private set; }
    public int SiteLength { get; private set; }
    byte[]? _orig;
    ulong _cave, _targetSlot, _counterSlot;
    /// <summary>Number of heart losses blocked since installation (counted by the routine itself).</summary>
    public uint Blocked => _counterSlot == 0 ? 0 : _m.Read<uint>(_counterSlot);
    Register _base, _index, _src, _spillBase = Register.None;
    int _scale; long _disp, _spillDisp;
    public bool Installed { get; private set; }
    public string Info { get; private set; } = "";

    public LifeGuard(ProcessMemory m) { _m = m; }

    // ------------------------------------------------------------------ analysis
    /// <summary>Accepts the instruction ending at <paramref name="ripAfter"/> if it is the expected locked cmpxchg.</summary>
    public bool Analyse(ulong ripAfter)
    {
        _spillBase = Register.None;
        var buf = _m.ReadBytes(ripAfter - 0x40, 0x40);
        if (buf == null) return false;
        for (int len = 3; len <= 15; len++)
        {
            var d = Decoder.Create(64, new ByteArrayCodeReader(buf, 0x40 - len, len)); d.IP = ripAfter - (ulong)len;
            d.Decode(out var ins);
            if (ins.IsInvalid || ins.NextIP != ripAfter) continue;
            if (ins.Mnemonic != Mnemonic.Cmpxchg || !ins.HasLockPrefix || ins.Op0Kind != OpKind.Memory || ins.Op1Kind != OpKind.Register) continue;
            if (ins.Op1Register.GetSize() != 4 || ins.MemoryBase == Register.None || ins.MemoryBase == Register.RIP || ins.MemorySize != MemorySize.UInt32) continue;
            if (len < 5) continue;
            Site = ins.IP; SiteLength = len;
            _base = ins.MemoryBase; _index = ins.MemoryIndex; _scale = ins.MemoryIndexScale; _disp = (long)ins.MemoryDisplacement64; _src = ins.Op1Register;
            FindSpill(buf, ripAfter - 0x40);
            Info = $"{ins} à longshot-game+0x{Site - _m.MainImage.Base:X}";
            return true;
        }
        return false;
    }

    /// <summary>The recompiler may have stored the new value's 64-bit register to the stack just before the CAS; that copy
    /// gets the same treatment so the game sees one consistent value.</summary>
    void FindSpill(byte[] buf, ulong bufIp)
    {
        var full = _src.GetFullRegister();
        for (int start = 0; start < 0x30; start++)
        {
            var d = Decoder.Create(64, new ByteArrayCodeReader(buf, start, (int)(Site - bufIp) - start)); d.IP = bufIp + (ulong)start;
            var list = new List<Instruction>();
            while (d.IP < Site) { d.Decode(out var i); if (i.IsInvalid) break; list.Add(i); }
            if (d.IP != Site || list.Count == 0) continue;
            for (int k = list.Count - 1; k >= 0 && k >= list.Count - 4; k--)
            {
                var i = list[k];
                if (i.Mnemonic == Mnemonic.Mov && i.Op0Kind == OpKind.Memory && i.MemoryBase == Register.RSP && i.MemoryIndex == Register.None
                    && i.Op1Kind == OpKind.Register && i.Op1Register == full)
                { _spillBase = Register.RSP; _spillDisp = (long)i.MemoryDisplacement64; return; }
                if (i.Op0Kind == OpKind.Register && i.Op0Register.GetFullRegister() == full) return;   // register rewritten after: no spill
            }
            return;
        }
    }

    // ------------------------------------------------------------------ calibration (hardware breakpoint)
    [DllImport("kernel32", SetLastError = true)] static extern bool DebugActiveProcess(int pid);
    [DllImport("kernel32", SetLastError = true)] static extern bool DebugActiveProcessStop(int pid);
    [DllImport("kernel32")] static extern bool DebugSetProcessKillOnExit(bool kill);
    [DllImport("kernel32", SetLastError = true)] static extern bool WaitForDebugEvent(IntPtr ev, uint ms);
    [DllImport("kernel32")] static extern bool ContinueDebugEvent(int pid, int tid, uint status);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, int tid);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetThreadContext(IntPtr h, IntPtr ctx);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetThreadContext(IntPtr h, IntPtr ctx);

    /// <summary>Address just after this guard's own instruction, for a write seen in its routine; otherwise unchanged.</summary>
    public ulong Original(ulong rip) => _cave != 0 && rip > _cave && rip < _cave + 0x1000 ? Site + (ulong)SiteLength : rip;

    /// <summary>Writes a frame-by-frame writer must reach in one listening; fewer means a menu, a pause or a loading.</summary>
    public const int MinWrites = 15;

    /// <summary>Returns the address just after the instruction that writes <paramref name="hostAddr"/> most often, with its
    /// number of writes; 0 when nothing wrote it. The game is attached as a debugger for at most
    /// <paramref name="timeoutMs"/>; detaching never closes the game.</summary>
    public static (ulong rip, int writes) Calibrate(ProcessMemory m, ulong hostAddr, int timeoutMs, Action<string> log)
    {
        const int CtxSize = 1232;
        IntPtr ev = Marshal.AllocHGlobal(0x100), raw = Marshal.AllocHGlobal(CtxSize + 16);
        IntPtr ctx = (IntPtr)(((long)raw + 15) & ~15L);
        var threads = new Dictionary<int, IntPtr>();
        bool attached = false, armed = false; var seen = new Dictionary<ulong, int>();
        void Arm(IntPtr th, bool on)
        {
            unsafe { new Span<byte>((void*)ctx, CtxSize).Clear(); }
            Marshal.WriteInt32(ctx, 0x30, 0x100010);   // CONTEXT_DEBUG_REGISTERS
            if (!GetThreadContext(th, ctx)) return;
            Marshal.WriteInt64(ctx, 0x48, on ? (long)hostAddr : 0);                       // Dr0
            Marshal.WriteInt64(ctx, 0x68, 0);                                             // Dr6
            Marshal.WriteInt64(ctx, 0x70, on ? (1 | (1 << 16) | (3 << 18)) : 0);           // Dr7: L0, write, 4 bytes
            SetThreadContext(th, ctx);
        }
        try
        {
            if (!DebugActiveProcess(m.Pid)) { log($"Calibration : attache impossible (erreur {Marshal.GetLastWin32Error()})"); return (0, 0); }
            attached = true;
            DebugSetProcessKillOnExit(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!WaitForDebugEvent(ev, 50)) continue;
                int code = Marshal.ReadInt32(ev, 0), pid = Marshal.ReadInt32(ev, 4), tid = Marshal.ReadInt32(ev, 8);
                uint cont = 0x00010002;   // DBG_CONTINUE
                switch (code)
                {
                    case 3: // CREATE_PROCESS: file handle at +0x10
                        CloseHandle(Marshal.ReadIntPtr(ev, 0x10)); goto case 2;
                    case 2: // CREATE_THREAD
                        var h = OpenThread(0x001F03FF, false, tid);
                        if (h != IntPtr.Zero) { threads[tid] = h; if (armed) Arm(h, true); }
                        break;
                    case 4: // EXIT_THREAD
                        if (threads.Remove(tid, out var eh)) CloseHandle(eh);
                        break;
                    case 6: // LOAD_DLL: file handle at +0x10
                        CloseHandle(Marshal.ReadIntPtr(ev, 0x10)); break;
                    case 1: // EXCEPTION
                        uint exc = (uint)Marshal.ReadInt32(ev, 0x10);
                        if (exc == 0x80000003 && !armed) { foreach (var t in threads.Values) Arm(t, true); armed = true; }
                        else if (exc == 0x80000004 && threads.TryGetValue(tid, out var th))
                        {
                            unsafe { new Span<byte>((void*)ctx, CtxSize).Clear(); }
                            Marshal.WriteInt32(ctx, 0x30, 0x10001F);
                            if (GetThreadContext(th, ctx) && (Marshal.ReadInt64(ctx, 0x68) & 1) != 0) { ulong rip = (ulong)Marshal.ReadInt64(ctx, 0xF8); seen[rip] = seen.GetValueOrDefault(rip) + 1; }
                            Marshal.WriteInt32(ctx, 0x30, 0x100010); Marshal.WriteInt64(ctx, 0x68, 0); SetThreadContext(th, ctx);
                        }
                        else cont = 0x80010001;  // not ours: let the game handle it
                        break;
                }
                ContinueDebugEvent(pid, tid, cont);
            }
        }
        finally
        {
            foreach (var t in threads.Values) { try { Arm(t, false); } catch { } }
            // Drain events other threads may already have queued (their breakpoint fired too) before detaching, so no
            // debug exception is left for the game to see.
            if (attached)
                for (int idle = 0; idle < 3;)
                {
                    if (!WaitForDebugEvent(ev, 30)) { idle++; continue; }
                    int code = Marshal.ReadInt32(ev, 0), pid = Marshal.ReadInt32(ev, 4), tid = Marshal.ReadInt32(ev, 8);
                    uint cont = 0x00010002;
                    if (code == 1)
                    {
                        uint exc = (uint)Marshal.ReadInt32(ev, 0x10);
                        if (exc != 0x80000004 && exc != 0x80000003) cont = 0x80010001;
                    }
                    else if (code is 3 or 6) CloseHandle(Marshal.ReadIntPtr(ev, 0x10));
                    else if (code == 2) { var h = OpenThread(0x001F03FF, false, tid); if (h != IntPtr.Zero) { Arm(h, false); CloseHandle(h); } }
                    ContinueDebugEvent(pid, tid, cont);
                }
            foreach (var t in threads.Values) CloseHandle(t);
            if (attached) DebugActiveProcessStop(m.Pid);
            Marshal.FreeHGlobal(ev); Marshal.FreeHGlobal(raw);
        }
        var best = seen.OrderByDescending(p => p.Value).FirstOrDefault();
        return (best.Key, best.Value);
    }

    // ------------------------------------------------------------------ patch
    static AssemblerRegister64 R64(Register r) => new(r);
    static AssemblerRegister32 R32(Register r) => new(r);

    AssemblerMemoryOperand Mem(bool sized)
    {
        var b = R64(_base);
        var f = sized ? __dword_ptr : __;
        return _index == Register.None ? f[b + (int)_disp] : f[b + R64(_index) * _scale + (int)_disp];
    }

    /// <summary>Redirects the CAS. <paramref name="targetHost"/> is the host address of Link's heart value.</summary>
    public bool Install(ulong targetHost, Action<string> log)
    {
        if (Installed) { SetTarget(targetHost); return true; }
        if (Site == 0) return false;
        _orig = _m.ReadBytes(Site, SiteLength);
        if (_orig == null || _orig[0] != 0xF0) { log("Blocage des dégâts : code inattendu, rien n'est modifié"); return false; }
        if (_cave == 0) _cave = _m.AllocNear(Site, 0x1000);
        if (_cave == 0) { log("Blocage des dégâts : mémoire proche introuvable"); return false; }

        var used = new HashSet<Register> { _base.GetFullRegister(), _index.GetFullRegister(), _src.GetFullRegister(), Register.RAX, Register.RSP };
        var scratch = new[] { Register.R11, Register.R10, Register.RDX, Register.R8 }.First(r => !used.Contains(r));
        var a = new Assembler(64);
        var orig = a.CreateLabel(); var tgt = a.CreateLabel(); var cnt = a.CreateLabel();
        var s = R64(scratch);
        a.push(s);
        a.lea(s, Mem(false));
        a.cmp(s, __qword_ptr[tgt]);
        a.pop(s);
        a.jne(orig);
        a.cmp(R32(_src), eax);
        a.jge(orig);
        a.mov(R32(_src), eax);
        a.@lock.inc(__dword_ptr[cnt]);
        if (_spillBase == Register.RSP) a.mov(__qword_ptr[rsp + (int)_spillDisp], R64(_src.GetFullRegister()));
        a.Label(ref orig);
        a.@lock.cmpxchg(Mem(true), R32(_src));
        a.jmp(Site + (ulong)SiteLength);
        a.Label(ref tgt);
        a.dq(targetHost);
        a.Label(ref cnt);
        a.dq(0UL);
        using var ms = new MemoryStream();
        a.Assemble(new StreamCodeWriter(ms), _cave, BlockEncoderOptions.ReturnNewInstructionOffsets);
        var code = ms.ToArray();
        _targetSlot = _cave + (ulong)code.Length - 16;
        _counterSlot = _cave + (ulong)code.Length - 8;
        if (!_m.WriteBytes(_cave, code)) return false;

        var jmp = new byte[SiteLength];
        long rel = (long)_cave - (long)(Site + 5);
        jmp[0] = 0xE9; BitConverter.GetBytes((int)rel).CopyTo(jmp, 1);
        for (int i = 5; i < jmp.Length; i++) jmp[i] = 0x90;
        if (!_m.WriteCode(Site, jmp)) { log("Blocage des dégâts : écriture du code refusée"); return false; }
        Installed = true;
        log($"Blocage des dégâts installé ({Info}) : le jeu ne peut plus baisser les cœurs de Link");
        return true;
    }

    public void SetTarget(ulong targetHost)
    {
        if (_targetSlot != 0 && _m.Read<ulong>(_targetSlot) != targetHost) _m.Write(_targetSlot, targetHost);
    }

    public void Remove(Action<string>? log)
    {
        if (!Installed || _orig == null) return;
        if (_m.WriteCode(Site, _orig)) { Installed = false; log?.Invoke("Blocage des dégâts retiré : code d'origine du jeu rétabli"); }
        // the routine stays allocated: a thread may still be returning through it
    }
}
