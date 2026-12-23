using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DeskCards;

internal record Link(Guid Id, string Name, bool Wireless, bool Up, ulong Receive, ulong Transmit,
    ulong RxBytes, ulong TxBytes)
{
    public string Kind => Wireless ? "Wi-Fi" : "Wired";
    public ulong Speed => Math.Max(Receive, Transmit);
    public string LinkRate => Up && Receive != Transmit && Receive != 0 && Transmit != 0
        ? $"↓ {Rate(Receive)}  ↑ {Rate(Transmit)}" : Rate(Speed);

    public static string Rate(double bits) => bits switch
    {
        >= 1_000_000_000 => FormattableString.Invariant($"{bits / 1_000_000_000:0.##} Gbps"),
        >= 1_000_000 => FormattableString.Invariant($"{bits / 1_000_000:0.##} Mbps"),
        >= 1_000 => FormattableString.Invariant($"{bits / 1_000:0.##} Kbps"),
        >= 0 => FormattableString.Invariant($"{bits:0} bps"),
        _ => "—"
    };

    // Three significant digits keep traffic readings a steady width. Below 1 Mbps everything stays in Kbps.
    public static (string Value, string Unit) SplitRate(double bits)
    {
        if (bits < 0) return ("—", "");
        double value;
        string unit;
        if (bits >= 1_000_000_000) { value = bits / 1_000_000_000; unit = "Gbps"; }
        else if (bits >= 1_000_000) { value = bits / 1_000_000; unit = "Mbps"; }
        else { value = bits / 1_000; unit = "Kbps"; }
        int decimals = value >= 100 ? 0 : value >= 10 ? 1 : 2;
        double rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        if (rounded >= 100 && decimals > 0)
            rounded = Math.Round(value, decimals = 0, MidpointRounding.AwayFromZero);
        if (rounded >= 1000 && unit != "Gbps")
        {
            unit = unit == "Kbps" ? "Mbps" : "Gbps";
            value = rounded / 1000;
            decimals = value >= 100 ? 0 : value >= 10 ? 1 : 2;
            rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        }
        return (rounded.ToString("F" + decimals, CultureInfo.InvariantCulture), unit);
    }

    public static string ShortRate(double bits)
    {
        var (value, unit) = SplitRate(bits);
        return unit.Length == 0 ? value : $"{value} {unit}";
    }
}

internal record LinkReading(Link Link, double Down, double Up, double AvgDown = -1, double AvgUp = -1);
internal record LinkChange(Guid Id, string Name, string Message, DateTimeOffset At, bool? Connected);
internal record MemoryReading(ulong Total, ulong Available)
{
    public ulong Used => Total - Available;
    public double Percent => 100d * Used / Total;
    public static string Gb(ulong value) => (value / 1073741824d).ToString("0.0", CultureInfo.InvariantCulture);
}

internal record DiskReading(string Name, string Label, ulong Total, ulong Free)
{
    public ulong Used => Total - Free;
    public double Percent => Total == 0 ? 0 : 100d * Used / Total;
}

internal sealed class MonitorState
{
    private readonly Dictionary<Guid, Link> previous = new();
    private readonly Dictionary<Guid, ulong> lastWiredSpeeds = new();
    private readonly Dictionary<Guid, LinkChange> latestWiredChanges = new();
    private readonly Dictionary<Guid, Queue<(long At, double Down, double Up)>> trafficSamples = new();
    internal const int TrafficWindowSeconds = 15;
    private long lastNetwork;
    private (ulong Idle, ulong Total)? previousCpu;
    private long lastUpdate;
    private int cpuBusyCount;
    private int memoryTightCount;

    public IReadOnlyList<LinkReading>? Links { get; private set; }
    public PowerReading Power { get; private set; } = new(null, null);
    public List<LinkChange> Changes { get; } = new();
    public MemoryReading? Memory { get; private set; }
    public DiskReading? Disk { get; private set; }
    public double? Cpu { get; private set; }
    public Queue<double?> CpuHistory { get; } = new();
    public Queue<double?> MemoryHistory { get; } = new();
    public Queue<double?> PowerHistory { get; } = new();
    public bool CpuBusy => cpuBusyCount >= 5;
    public bool MemoryTight => memoryTightCount >= 5;
    public double RecentCpuPeak => CpuHistory.OfType<double>().DefaultIfEmpty().Max();
    public double RecentMemoryPeak => MemoryHistory.OfType<double>().DefaultIfEmpty().Max();

    internal void UpdatePower(PowerReading reading)
    {
        if (Power.Watts is not null && reading.Watts is not null && reading.Scope != Power.Scope)
            PowerHistory.Clear();
        Power = reading;
        Push(PowerHistory, Power.Watts);
    }

    public LinkChange? LinkNotice
    {
        get
        {
            var events = latestWiredChanges.Values.OrderByDescending(change => change.At);
            return events.FirstOrDefault(change => change.Connected == false)
                ?? events.FirstOrDefault(change => DateTimeOffset.Now - change.At < TimeSpan.FromMinutes(20));
        }
    }

    public void Update()
    {
        long now = Stopwatch.GetTimestamp();
        if (lastUpdate != 0 && Stopwatch.GetElapsedTime(lastUpdate, now).TotalSeconds > 4)
        {
            Push(CpuHistory, null);
            Push(MemoryHistory, null);
            previousCpu = null;
            cpuBusyCount = memoryTightCount = 0;
        }
        lastUpdate = now;

        Memory = Native.ReadMemory();
        Push(MemoryHistory, Memory?.Percent);
        Disk = Native.ReadDisk();
        memoryTightCount = Memory?.Percent >= 90 ? Math.Min(5, memoryTightCount + 1) : 0;

        var clocks = Native.ReadCpuTimes();
        Cpu = null;
        if (clocks is { } current && previousCpu is { } prior && current.Total > prior.Total &&
            current.Idle >= prior.Idle)
            Cpu = Math.Clamp(100d * (1 - (current.Idle - prior.Idle) / (double)(current.Total - prior.Total)), 0, 100);
        previousCpu = clocks;
        Push(CpuHistory, Cpu);
        cpuBusyCount = Cpu >= 85 ? Math.Min(5, cpuBusyCount + 1) : 0;

        UpdateLinks(Native.ReadLinks(), now);
    }

    private void UpdateLinks(IReadOnlyList<Link>? links, long now)
    {
        if (links is null)
        {
            Links = null;
            trafficSamples.Clear();
            lastNetwork = 0;
            return;
        }
        double dt = lastNetwork == 0 ? 0 : Stopwatch.GetElapsedTime(lastNetwork, now).TotalSeconds;
        if (dt < 0 || dt >= 4) trafficSamples.Clear();
        List<LinkReading> readings = new();
        foreach (var link in links)
        {
            double down = -1, up = -1;
            if (previous.TryGetValue(link.Id, out var old))
            {
                if (old.Up != link.Up)
                {
                    string message = (link.Wireless, link.Up) switch
                    {
                        (true, true) => "Wi-Fi connected",
                        (true, false) => "Wi-Fi dropped",
                        (false, true) when latestWiredChanges.TryGetValue(link.Id, out var loss) &&
                            loss.Connected == false => "Ethernet restored",
                        (false, true) => "Ethernet connected",
                        _ => "Ethernet dropped",
                    };
                    if (link.Up && !link.Wireless && link.Speed > 0 &&
                        lastWiredSpeeds.TryGetValue(link.Id, out ulong previousSpeed) && previousSpeed != link.Speed)
                        message += $" · {Link.Rate(previousSpeed)} → {Link.Rate(link.Speed)}";
                    AddChange(link, message, link.Up);
                }
                else if (old.Up && link.Up && !link.Wireless && old.Speed > 0 && link.Speed > 0 &&
                         old.Speed != link.Speed)
                    AddChange(link, $"{Link.Rate(old.Speed)} → {Link.Rate(link.Speed)}");
                if (old.Up && link.Up && dt is > 0 and < 4 && link.RxBytes >= old.RxBytes && link.TxBytes >= old.TxBytes)
                {
                    down = (link.RxBytes - old.RxBytes) * 8d / dt;
                    up = (link.TxBytes - old.TxBytes) * 8d / dt;
                }
            }
            else if (link.Up && !link.Wireless &&
                     latestWiredChanges.TryGetValue(link.Id, out var prior) && prior.Connected == false)
                AddChange(link, "Ethernet restored", true);
            if (link.Up && !link.Wireless && link.Speed > 0) lastWiredSpeeds[link.Id] = link.Speed;
            double avgDown = -1, avgUp = -1;
            if (link.Up && down >= 0 && up >= 0)
            {
                if (!trafficSamples.TryGetValue(link.Id, out var samples))
                    trafficSamples[link.Id] = samples = new();
                samples.Enqueue((now, down, up));
                while (samples.Count > 0 && Stopwatch.GetElapsedTime(samples.Peek().At, now).TotalSeconds > TrafficWindowSeconds)
                    samples.Dequeue();
                double sumDown = 0, sumUp = 0;
                foreach (var sample in samples) { sumDown += sample.Down; sumUp += sample.Up; }
                avgDown = sumDown / samples.Count;
                avgUp = sumUp / samples.Count;
            }
            else if (!link.Up) trafficSamples.Remove(link.Id);
            readings.Add(new(link, down, up, avgDown, avgUp));
        }
        foreach (var gone in previous.Values.Where(p => p.Up && links.All(l => l.Id != p.Id)))
        {
            AddChange(gone, gone.Wireless ? "Wi-Fi adapter removed" : "Ethernet dropped", false);
            trafficSamples.Remove(gone.Id);
        }
        previous.Clear();
        foreach (var link in links) previous[link.Id] = link;
        lastNetwork = now;
        Links = readings.OrderByDescending(r => r.Link.Up).ThenBy(r => r.Link.Wireless)
            .ThenBy(r => r.Link.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void AddChange(Link link, string message, bool? connected = null)
    {
        var change = new LinkChange(link.Id, link.Name, message, DateTimeOffset.Now, connected);
        Changes.Insert(0, change);
        if (!link.Wireless) latestWiredChanges[link.Id] = change;
        if (Changes.Count > 20) Changes.RemoveAt(20);
    }

    private static void Push(Queue<double?> history, double? value)
    {
        history.Enqueue(value);
        if (history.Count > 60) history.Dequeue();
    }

    public static MonitorState Preview(string network = "both")
    {
        var state = new MonitorState
        {
            Memory = new(64UL << 30, 22_334_046_208),
            Disk = new("C:", "C: Windows", 953UL << 30, 412UL << 30),
            Cpu = 27,
            Power = new(37.8, 85.2),
        };
        ulong speed = network switch
        {
            "gigabit" => 1_000_000_000,
            "fast" => 10_000_000_000,
            _ => 100_000_000,
        };
        var wired = new Link(Guid.NewGuid(), "Workstation", false, true, speed, speed, 0, 0);
        var wifi = new Link(Guid.NewGuid(), "Wi-Fi", true, true, 866_700_000, 780_000_000, 0, 0);
        wifi = wifi with { Up = network is not ("no-link" or "gigabit" or "fast") };
        var startingLink = network switch
        {
            "both" => wired with { Receive = 10_000_000_000, Transmit = 10_000_000_000 },
            "wifi" => wired with { Up = false },
            _ => wired,
        };
        long now = Stopwatch.GetTimestamp();
        if (network == "restored")
        {
            state.UpdateLinks([wired, wifi], now - 2 * Stopwatch.Frequency);
            startingLink = wired with { Up = false };
        }
        state.UpdateLinks([startingLink, wifi], now - Stopwatch.Frequency);
        state.UpdateLinks([
            wired with { Up = network is "both" or "restored" or "gigabit" or "fast", RxBytes = 1_112_500, TxBytes = 92_500 },
            wifi with { RxBytes = 52_500, TxBytes = 10_875 },
        ], now);
        for (int i = 0; i < 60; i++)
        {
            Push(state.CpuHistory, i == 59 ? state.Cpu :
                Math.Max(0, 19 + 6 * Math.Sin(i * .68) + 50 * Math.Exp(-Math.Pow((i - 32) / 3.3, 2)) + (i % 7) * 1.8));
            Push(state.MemoryHistory, 63 + 4 * Math.Min(1, i / 35d) + Math.Sin(i / 3d));
            Push(state.PowerHistory, i == 59 ? state.Power.Watts :
                75 + i * .8 + 20 * Math.Sin(i / 6d) + 46 * Math.Exp(-Math.Pow((i - 22) / 4d, 2)));
        }
        return state;
    }
}

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct InterfaceRow
    {
        internal ulong Luid;
        internal uint Index;
        internal Guid Guid;
        internal fixed char Alias[257];
        internal fixed char Description[257];
        internal uint AddressLength;
        internal fixed byte Address[32];
        internal fixed byte PermanentAddress[32];
        internal uint Mtu, Type, TunnelType, MediaType, PhysicalMedium, AccessType, DirectionType;
        internal byte Flags;
        internal uint OperStatus, AdminStatus, ConnectState;
        internal Guid NetworkGuid;
        internal uint ConnectionType;
        internal ulong TransmitSpeed, ReceiveSpeed;
        internal fixed ulong Counters[18];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceTableStart
    {
        internal uint Count;
        internal InterfaceRow First;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length, Load;
        internal ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern uint GetIfTable2(out nint table);
    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern void FreeMibTable(nint table);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    internal static unsafe Link[]? ReadLinks()
    {
        if (GetIfTable2(out nint table) != 0 || table == 0) return null;
        try
        {
            uint count = (uint)Marshal.ReadInt32(table);
            if (count > 65536) return null;
            int offset = Marshal.OffsetOf<InterfaceTableStart>(nameof(InterfaceTableStart.First)).ToInt32();
            var rows = (InterfaceRow*)(table + offset);
            List<Link> result = new();
            for (int i = 0; i < count; i++)
            {
                InterfaceRow* row = rows + i;
                if ((row->Flags & 1) == 0 || (row->Flags & 2) != 0 || row->Type is not (6 or 71)) continue;
                var name = new string(row->Alias, 0, 257).TrimEnd('\0');
                bool up = row->OperStatus == 1 && row->ConnectState != 2;
                result.Add(new(row->Guid, name, row->Type == 71, up, Rate(row->ReceiveSpeed), Rate(row->TransmitSpeed),
                    row->Counters[0], row->Counters[9]));
            }
            return result.ToArray();
        }
        finally { FreeMibTable(table); }

        static ulong Rate(ulong bits) => bits == ulong.MaxValue ? 0 : bits;
    }

    internal static MemoryReading? ReadMemory()
    {
        var data = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref data) && data.Total != 0 && data.Available <= data.Total
            ? new(data.Total, data.Available) : null;
    }

    internal static (ulong Idle, ulong Total)? ReadCpuTimes() =>
        GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) ? (idle, kernel + user) : null;

    internal static DiskReading? ReadDisk()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0) return null;
            string name = drive.Name.TrimEnd('\\');
            string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? name : $"{name} {drive.VolumeLabel.Trim()}";
            ulong free = (ulong)Math.Max(0L, drive.TotalFreeSpace);
            return new DiskReading(name, label, (ulong)drive.TotalSize, free);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}


