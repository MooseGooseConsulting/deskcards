using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCards;

internal sealed record PowerReading(double? CpuWatts, double? GpuWatts)
{
    public double? Watts => CpuWatts.HasValue || GpuWatts.HasValue
        ? CpuWatts.GetValueOrDefault() + GpuWatts.GetValueOrDefault() : null;

    public string Scope => (CpuWatts.HasValue, GpuWatts.HasValue) switch
    {
        (true, true) => "CPU + GPU",
        (true, false) => "CPU only",
        (false, true) => "GPU only",
        _ => "No reading",
    };
}

internal sealed class PowerMonitor : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private PowerReading latest = new(null, null);
    public PowerReading Latest => Volatile.Read(ref latest);

    public PowerMonitor()
    {
        var token = stop.Token;
        _ = Task.Run(async () =>
        {
            using var sensors = new PowerSensors();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                do Volatile.Write(ref latest, sensors.Read());
                while (await timer.WaitForNextTickAsync(token));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        });
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}

internal sealed class PowerSensors : IDisposable
{
    private const uint PdhFormatDouble = 0x200;
    private readonly nint query;
    private readonly nint cpuCounter;
    private readonly bool hasNvml;

    public PowerSensors()
    {
        if (PdhOpenQuery(null, 0, out query) == 0)
        {
            // The package includes its CPU core domains. Reading those separately would double-count them.
            if (PdhAddEnglishCounter(query, @"\Energy Meter(RAPL_Package0_PKG)\Power", 0, out cpuCounter) != 0)
                cpuCounter = 0;
        }
        try { hasNvml = nvmlInit_v2() == 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }

    public PowerReading Read() => new(ReadCpu(), ReadGpu());

    private double? ReadCpu()
    {
        if (cpuCounter == 0 || PdhCollectQueryData(query) != 0 ||
            PdhGetFormattedCounterValue(cpuCounter, PdhFormatDouble, 0, out var value) != 0 ||
            value.Status > 1 || !double.IsFinite(value.Value) || value.Value <= 0)
            return null;
        return value.Value / 1000;
    }

    private double? ReadGpu()
    {
        if (!hasNvml) return null;
        try
        {
            if (nvmlDeviceGetCount_v2(out uint count) != 0 || count == 0) return null;
            double watts = 0;
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out nint device) != 0 ||
                    nvmlDeviceGetPowerUsage(device, out uint milliwatts) != 0)
                    return null;
                watts += milliwatts / 1000d;
            }
            return watts;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        if (hasNvml) nvmlShutdown();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQuery(string? source, nint userData, out nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out PdhValue value);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
}

/// <summary>Load, power, memory and temperature of this PC's first NVIDIA GPU, quick enough to draw a live trace from.</summary>
internal sealed class GpuReader : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Load { internal uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Memory { internal ulong Total, Free, Used; }

    private readonly bool started;
    private readonly nint device;
    private readonly string name = "";
    private readonly double limit, total;

    internal bool Works { get; }

    internal GpuReader()
    {
        try
        {
            started = PowerSensors.nvmlInit_v2() == 0;
            if (!started || PowerSensors.nvmlDeviceGetHandleByIndex_v2(0, out device) != 0) return;
            byte[] text = new byte[96];
            if (nvmlDeviceGetName(device, text, 96) == 0)
                name = System.Text.Encoding.UTF8.GetString(text).TrimEnd('\0').Replace("NVIDIA ", "").Replace("GeForce ", "");
            if (nvmlDeviceGetEnforcedPowerLimit(device, out uint milliwatts) == 0) limit = milliwatts / 1000d;
            if (nvmlDeviceGetMemoryInfo(device, out var memory) == 0) total = memory.Total / 1073741824d;
            Works = limit > 0 && Read() is not null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }

    internal object? Read()
    {
        if (nvmlDeviceGetUtilizationRates(device, out var load) != 0 || PowerSensors.nvmlDeviceGetPowerUsage(device, out uint power) != 0 ||
            nvmlDeviceGetTemperature(device, 0, out uint temp) != 0 || nvmlDeviceGetMemoryInfo(device, out var memory) != 0) return null;
        return new { name, load = load.Gpu, power = power / 1000d, limit, temp, used = memory.Used / 1073741824d, memory = total };
    }

    public void Dispose() { if (started) PowerSensors.nvmlShutdown(); }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetName(nint device, byte[] name, uint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(nint device, out Load load);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo(nint device, out Memory memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(nint device, uint sensor, out uint celsius);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetEnforcedPowerLimit(nint device, out uint milliwatts);
}
