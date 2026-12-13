using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Soneca;

internal sealed record GpuSample(string Name, double? Load = null, uint? Temperature = null,
    double? UsedGb = null, double? TotalGb = null);
internal sealed record AppLoad(string Name, double? Cpu, long Memory);
internal sealed record Diagnostics(PcPerformance Pc, long Stamp, DateTime Captured, GpuSample? Gpu,
    DiskUsage[] Drives, double? Read, double? Write, int Processes, AppLoad[] TopCpu, AppLoad[] TopMemory, string[] Alerts)
{
    public double? Ram => Pc.Computer.TotalMemoryGb > 0
        ? 100 * Pc.Computer.MemoryInUseGb / Pc.Computer.TotalMemoryGb : null;

    // Only expose the display fields. Never send process arguments, paths or account details.
    public object ForMobile() => new
    {
        Stamp, Pc.ProcessorLoad, Pc.ProcessorName, Pc.ProcessorGroups, Pc.Network, Pc.Traffic,
        UptimeMinutes = (long)Pc.Computer.Uptime.TotalMinutes, Gpu, Drives, Read, Write, Processes, TopCpu, TopMemory, Alerts
    };
}

// Both clients share the last sample and in-flight work. No background loop when the views are closed.
internal sealed class LiveDiagnostics
{
    public static readonly LiveDiagnostics Shared = new();
    private readonly object gate = new();
    private readonly PcPerformanceSampler sampler = new();
    private readonly HardwareCounters hardware = new();
    private Task<Diagnostics>? current;
    private long previous;
    private Dictionary<int, (string Name, double Time)> processTimes = new();

    public Task<Diagnostics> ReadAsync()
    {
        lock (gate)
        {
            if (current is null || current.IsCompleted &&
                (!current.IsCompletedSuccessfully || Stopwatch.GetElapsedTime(current.Result.Stamp).TotalSeconds >= 1.5))
                current = Task.Run(Read);
            return current;
        }
    }

    internal static double? CpuShare(double now, double before, double seconds, int threads) =>
        seconds is > 0 and <= 10 && threads > 0 && now >= before
            ? Math.Clamp(100 * (now - before) / (seconds * threads), 0, 100) : null;

    internal static string[] Warnings(PcPerformance pc, DiskUsage[] disks)
    {
        var warnings = new List<string>();
        if (pc.ProcessorLoad >= 90) warnings.Add("CPU em 90% ou mais. Confira os processos em destaque.");
        if (pc.Computer.TotalMemoryGb > 0 && pc.Computer.MemoryInUseGb >= .9 * pc.Computer.TotalMemoryGb)
            warnings.Add("Pouca memória disponível. Veja quais aplicativos mais usam RAM.");
        foreach (var disk in disks.Where(d => d.Free < d.Total * .1))
            warnings.Add($"Menos de 10% de espaço livre em {disk.Volume}");
        if (!pc.Computer.NetworkAvailable) warnings.Add("Nenhuma interface de rede ativa.");
        return warnings.ToArray();
    }

    private Diagnostics Read()
    {
        var pc = sampler.Read();
        long now = Stopwatch.GetTimestamp();
        double seconds = previous == 0 ? 0 : Stopwatch.GetElapsedTime(previous, now).TotalSeconds;
        var apps = new List<AppLoad>();
        var next = new Dictionary<int, (string, double)>();
        int count = 0;
        try
        {
            var processes = Process.GetProcesses();
            count = processes.Length;
            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        int pid = process.Id;
                        if (pid == 0) continue;
                        var name = process.ProcessName;
                        if (name.Length > 36) name = name[..35] + "…";
                        var memory = process.WorkingSet64;
                        double? load = null;
                        try
                        {
                            double time = process.TotalProcessorTime.TotalSeconds;
                            next[pid] = (name, time);
                            if (processTimes.TryGetValue(pid, out var old) && old.Name == name)
                                load = CpuShare(time, old.Time, seconds, pc.Computer.ProcessorCount);
                        }
                        catch (Exception e) when (Unavailable(e)) { }
                        apps.Add(new(name, load, memory));
                    }
                    catch (Exception e) when (Unavailable(e)) { }
                }
            }
        }
        catch (Exception e) when (Unavailable(e)) { }
        processTimes = next;
        previous = now;
        var drives = pc.Volumes ?? [];
        var io = hardware.DiskRates(seconds);
        return new(pc, now, DateTime.Now, hardware.Gpu(), drives, io.Read, io.Write, count,
            apps.Where(a => a.Cpu.HasValue).OrderByDescending(a => a.Cpu).Take(4).ToArray(),
            apps.OrderByDescending(a => a.Memory).Take(4).ToArray(), Warnings(pc, drives));
    }

    private static bool Unavailable(Exception e) => e is System.ComponentModel.Win32Exception
        or InvalidOperationException or NotSupportedException or UnauthorizedAccessException;
}

internal sealed class HardwareCounters
{
    private IntPtr query, reads, writes;
    private bool initialized;
    private readonly Lazy<string?> adapter = new(() =>
    {
        try
        {
            using var card = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
            return card?.GetValue("DriverDesc") as string;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    });

    public (double? Read, double? Write) DiskRates(double seconds)
    {
        if (!initialized)
        {
            initialized = true;
            if (PdhOpenQueryW(null, 0, out query) != 0) return default;
            PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", 0, out reads);
            PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", 0, out writes);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => PdhCloseQuery(query);
        }
        if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0 || seconds is <= 0 or > 10) return default;
        return (Value(reads), Value(writes));
    }

    private static double? Value(IntPtr counter) => counter != IntPtr.Zero &&
        PdhGetFormattedCounterValue(counter, 0x200, IntPtr.Zero, out var value) == 0 &&
        value.Status <= 1 && double.IsFinite(value.Number) && value.Number >= 0 ? value.Number : null;

    private bool? nvidia;
    private static bool InitializeNvidia()
    {
        if (nvmlInit_v2() != 0) return false;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => nvmlShutdown();
        return true;
    }
    public GpuSample? Gpu()
    {
        try
        {
            if ((nvidia ??= InitializeNvidia()) && nvmlDeviceGetHandleByIndex_v2(0, out var device) == 0)
            {
                var label = new StringBuilder(128);
                var name = nvmlDeviceGetName(device, label, 128) == 0 ? label.ToString() : "NVIDIA";
                bool memory = nvmlDeviceGetMemoryInfo(device, out var vram) == 0 && vram.Total > 0;
                return new(name, nvmlDeviceGetUtilizationRates(device, out var usage) == 0 ? usage.Core : null,
                    nvmlDeviceGetTemperature(device, 0, out uint temp) == 0 ? temp : null,
                    memory ? vram.Used / 1073741824d : null, memory ? vram.Total / 1073741824d : null);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { nvidia = false; }
        return adapter.Value is string fallback ? new(fallback) : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Counter { public uint Status; public double Number; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, nuint data, out IntPtr handle);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr handle, string path, nuint data, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr handle);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Counter value);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Core, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct VideoMemory { public ulong Total, Free, Used; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder label, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out VideoMemory value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint value);
}
