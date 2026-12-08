using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Trainer.Core.Memory;

/// <summary>Read/write access to another process. Only data is ever written (never executable code).</summary>
public sealed class ProcessMemory : IDisposable
{
    const uint PROCESS_VM_READ = 0x10, PROCESS_VM_WRITE = 0x20, PROCESS_VM_OPERATION = 0x08, PROCESS_QUERY_INFORMATION = 0x400,
        PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x100000;

    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", SetLastError = true)] static extern unsafe bool ReadProcessMemory(IntPtr h, ulong addr, void* buf, nuint size, out nuint read);
    [DllImport("kernel32", SetLastError = true)] static extern unsafe bool WriteProcessMemory(IntPtr h, ulong addr, void* buf, nuint size, out nuint written);
    [DllImport("kernel32", SetLastError = true)] static extern nuint VirtualQueryEx(IntPtr h, ulong addr, out MBI info, nuint size);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder name, ref uint size);

    [StructLayout(LayoutKind.Sequential)]
    struct MBI { public ulong BaseAddress, AllocationBase; public uint AllocationProtect; public uint _pad0; public ulong RegionSize; public uint State, Protect, Type, _pad1; }

    public readonly record struct Region(ulong Base, ulong Size, uint State, uint Protect, uint Type, ulong AllocationBase)
    {
        public bool IsCommitted => State == 0x1000;
        public bool IsReadWrite => IsCommitted && (Protect & 0x100) == 0 && (Protect & 0xFF) is 0x04 or 0x40;
    }

    public IntPtr Handle { get; }
    public int Pid { get; }
    public string ExePath { get; }
    public DateTime StartTime { get; }

    public ProcessMemory(Process p)
    {
        Pid = p.Id;
        Handle = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE | 0x800 /* SUSPEND_RESUME */, false, p.Id);
        if (Handle == IntPtr.Zero) throw new InvalidOperationException($"accès au processus {p.Id} refusé (erreur {Marshal.GetLastWin32Error()})");
        ExePath = ImagePath(Handle) ?? "";
        try { StartTime = p.StartTime; } catch { StartTime = DateTime.Now; }
    }

    static string? ImagePath(IntPtr h)
    {
        var sb = new StringBuilder(1024); uint n = (uint)sb.Capacity;
        return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
    }

    public static string? ImagePathOf(Process p)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
        if (h == IntPtr.Zero) return null;
        try { return ImagePath(h); } finally { CloseHandle(h); }
    }

    public bool IsAlive => WaitForSingleObject(Handle, 0) == 0x102;

    public unsafe bool TryRead(ulong addr, Span<byte> buf)
    {
        if (buf.Length == 0) return true;
        fixed (byte* p = buf) return ReadProcessMemory(Handle, addr, p, (nuint)buf.Length, out var r) && r == (nuint)buf.Length;
    }

    public byte[]? ReadBytes(ulong addr, int len) { var b = new byte[len]; return TryRead(addr, b) ? b : null; }

    public unsafe bool TryRead<T>(ulong addr, out T v) where T : unmanaged
    {
        T tmp = default;
        bool ok = ReadProcessMemory(Handle, addr, &tmp, (nuint)sizeof(T), out var r) && r == (nuint)sizeof(T);
        v = ok ? tmp : default;
        return ok;
    }

    public T Read<T>(ulong addr) where T : unmanaged => TryRead<T>(addr, out var v) ? v : default;

    public unsafe bool Write<T>(ulong addr, T value) where T : unmanaged
        => WriteProcessMemory(Handle, addr, &value, (nuint)sizeof(T), out var w) && w == (nuint)sizeof(T);

    public unsafe bool WriteBytes(ulong addr, ReadOnlySpan<byte> data)
    {
        fixed (byte* p = data) return WriteProcessMemory(Handle, addr, p, (nuint)data.Length, out var w) && w == (nuint)data.Length;
    }

    public Region? Query(ulong addr)
    {
        if (VirtualQueryEx(Handle, addr, out var m, (nuint)Marshal.SizeOf<MBI>()) == 0) return null;
        return new Region(m.BaseAddress, m.RegionSize, m.State, m.Protect, m.Type, m.AllocationBase);
    }

    public IEnumerable<Region> Regions(ulong from, ulong to)
    {
        ulong a = from;
        while (a < to)
        {
            var r = Query(a);
            if (r == null || r.Value.Size == 0) yield break;
            yield return r.Value;
            ulong next = r.Value.Base + r.Value.Size;
            if (next <= a) yield break;
            a = next;
        }
    }

    // ------------------------------------------------------------------ code (in memory only, never on disk)
    [DllImport("kernel32", SetLastError = true)] static extern bool VirtualProtectEx(IntPtr h, ulong addr, nuint size, uint prot, out uint old);
    [DllImport("kernel32", SetLastError = true)] static extern ulong VirtualAllocEx(IntPtr h, ulong addr, nuint size, uint type, uint prot);
    [DllImport("kernel32", SetLastError = true)] static extern bool VirtualFreeEx(IntPtr h, ulong addr, nuint size, uint type);
    [DllImport("kernel32")] static extern bool FlushInstructionCache(IntPtr h, ulong addr, nuint size);
    [DllImport("ntdll")] static extern int NtSuspendProcess(IntPtr h);
    [DllImport("ntdll")] static extern int NtResumeProcess(IntPtr h);

    /// <summary>Host executable image (longshot-game.exe) in the game process.</summary>
    public (ulong Base, int Size) MainImage { get; private set; }

    public void LoadMainImage(Process p)
    {
        try { var m = p.MainModule; if (m != null) MainImage = ((ulong)m.BaseAddress, m.ModuleMemorySize); } catch { }
    }

    /// <summary>Replaces code bytes while every game thread is suspended (a suspended thread is always at an instruction
    /// boundary, so no thread can run a half-written instruction).</summary>
    public bool WriteCode(ulong addr, ReadOnlySpan<byte> data)
    {
        if (NtSuspendProcess(Handle) != 0) return false;
        try
        {
            if (!VirtualProtectEx(Handle, addr, (nuint)data.Length, 0x40, out var old)) return false;
            bool ok = WriteBytes(addr, data);
            VirtualProtectEx(Handle, addr, (nuint)data.Length, old, out _);
            FlushInstructionCache(Handle, addr, (nuint)data.Length);
            return ok;
        }
        finally { NtResumeProcess(Handle); }
    }

    /// <summary>Executable memory within ±2 GB of <paramref name="near"/> (reachable by a rel32 jump).</summary>
    public ulong AllocNear(ulong near, int size)
    {
        const ulong Gran = 0x10000, Range = 0x7000_0000;
        for (ulong d = Gran; d < Range; d += Gran)
            foreach (var a in new[] { (near & ~(Gran - 1)) - d, (near & ~(Gran - 1)) + d })
            {
                if (Query(a) is not { State: 0x10000 }) continue;   // MEM_FREE
                ulong r = VirtualAllocEx(Handle, a, (nuint)size, 0x3000, 0x40);
                if (r != 0) return r;
            }
        return 0;
    }

    public void Free(ulong addr) { if (addr != 0) VirtualFreeEx(Handle, addr, 0, 0x8000); }

    public void Dispose() => CloseHandle(Handle);
}
