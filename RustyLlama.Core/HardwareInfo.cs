using System.Runtime.InteropServices;
namespace RustyLlama;

public sealed record GpuCapacity(string Name, long DedicatedBytes)
{
    public override string ToString() => $"{Name} ({DedicatedBytes / 1073741824d:0.#} GiB dedicated)";
}
public sealed record HardwareSnapshot(long? TotalRamBytes, long? AvailableRamBytes, IReadOnlyList<GpuCapacity> Gpus);

/// <summary>Read-only Windows capacity information. No inference, subprocesses, driver changes or registry writes.</summary>
public static class HardwareInfo
{
    public static HardwareSnapshot Capture()
    {
        long? total = null, available = null; var gpus = new List<GpuCapacity>();
        if (!OperatingSystem.IsWindows()) return new(null, null, gpus);
        try { var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() }; if (GlobalMemoryStatusEx(ref memory)) { total = (long)Math.Min(memory.TotalPhysical, (ulong)long.MaxValue); available = (long)Math.Min(memory.AvailablePhysical, (ulong)long.MaxValue); } }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException) { }
        nint factory = 0;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == 0) return new(total, available, gpus);
            // IDXGIObject (slots 3-6), IDXGIFactory (7-11), then IDXGIFactory1::EnumAdapters1 (12).
            var enumerate = Method<EnumAdapters>(factory, 12);
            for (uint i = 0; i < 32; i++)
            {
                if (enumerate(factory, i, out var adapter) < 0) break;
                if (adapter == 0) continue;
                try
                {
                    // IDXGIAdapter::EnumOutputs/GetDesc/CheckInterfaceSupport (7-9), GetDesc1 (10).
                    if (Method<GetDescription>(adapter, 10)(adapter, out var description) >= 0 && (description.Flags & 2) == 0 && description.DedicatedVideoMemory > 0 && description.DedicatedVideoMemory <= long.MaxValue)
                        gpus.Add(new(description.Description.Trim(), (long)description.DedicatedVideoMemory));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException) { }
        finally { if (factory != 0) Marshal.Release(factory); }
        return new(total, available, gpus.OrderByDescending(g => g.DedicatedBytes).ToArray());
    }
    private static T Method<T>(nint instance, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    [DllImport("dxgi.dll", ExactSpelling = true)] private static extern int CreateDXGIFactory1(ref Guid iid, out nint factory);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumAdapters(nint factory, uint index, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDescription(nint adapter, out AdapterDescription description);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Vendor, Device, Subsystem, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
}

public sealed record ModelAdvice(string Rating, long LowerBytes, long UpperBytes, int RecommendedContext, string Guidance)
{
    public string Summary => $"{Rating}\nIllustrative memory range: {LowerBytes / 1073741824d:0.0}-{UpperBytes / 1073741824d:0.0} GiB. Suggested starting context: {RecommendedContext:N0}.\n{Guidance}";
}
public static class ModelAdvisor
{
    private const double GiB = 1073741824d;
    public static ModelAdvice Assess(long bytes, HardwareSnapshot hardware, GpuCapacity? gpu, int context = 4096)
    {
        if (bytes <= 0 || bytes > 1_099_511_627_776 || context is < 512 or > 131072) throw new ArgumentException("Invalid model size or context.");
        // File size cannot predict architecture, KV layout, runtime buffers or driver allocations.
        // Use an explicitly illustrative range and capacity headroom, never a compatibility guarantee.
        long Low(int c) => (long)Math.Ceiling(bytes * 1.05 + GiB * (0.75 + 0.25 * c / 4096d));
        long High(int c) => (long)Math.Ceiling(bytes * 1.20 + GiB * (1 + 2 * c / 4096d));
        var capacity = gpu?.DedicatedBytes;
        string rating = capacity is not > 0 ? "GPU capacity unavailable" : High(context) <= capacity.Value * 0.8 ? "Within the conservative capacity estimate" : Low(context) <= capacity.Value * 0.9 ? "Tight or uncertain GPU fit" : "Likely exceeds this GPU's dedicated capacity";
        var contextBudget = capacity ?? hardware.AvailableRamBytes;
        int start = contextBudget is > 0 ? new[] { 4096, 2048, 1024 }.FirstOrDefault(c => High(c) <= contextBudget.Value * 0.8, 1024) : 4096;
        string ram = hardware.AvailableRamBytes is long free ? (High(start) <= free * 0.8 ? "Available system RAM is within this estimate for CPU use; speed may be much lower." : "Available system RAM is also tight; close other applications or choose a smaller model.") : "Available system RAM could not be read.";
        // When the GPU is tight, point at the profile options that trade speed or precision for memory.
        string tuning = capacity is > 0 && High(context) > capacity.Value * 0.8
            ? " To fit more on this GPU, open the profile's Advanced llama.cpp options: Automatic fit puts only the layers that fit on the GPU (the rest run slower on the CPU), an 8-bit KV cache roughly halves the context's memory, and for Mixture-of-Experts models \"MoE layers on the CPU\" moves expert weights to system RAM."
            : "";
        return new(rating, Low(context), High(context), start, "Heuristic for a single text model, not a measured requirement. Actual use can fall outside this range. Dedicated VRAM is total capacity, not free VRAM; games and other models may already occupy it. No multi-GPU pooling or shared-memory assumption. " + ram + " Prefer a smaller model or Q4 quantization when capacity is tight. Architecture, chat template, GPU backend and license must still be checked with the explicit setup test. Nothing is applied automatically." + tuning);
    }
}
