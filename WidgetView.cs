using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace DeskCards;

internal enum WidgetKind { Network, Ram, Cpu, Power, Disk, Shortcuts }

internal sealed class WidgetView : FrameworkElement
{
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface DisplayFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface MonoFace = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly WidgetKind kind;
    private readonly MonitorState state;
    internal ShortcutProfile Profile { get; set; } = ShortcutProfile.Unknown;

    internal WidgetView(WidgetKind kind, MonitorState state)
    {
        this.kind = kind;
        this.state = state;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        RenderOptions.SetClearTypeHint(this, ClearTypeHint.Auto);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        switch (kind)
        {
            case WidgetKind.Network: Network(dc); break;
            case WidgetKind.Ram: Memory(dc); break;
            case WidgetKind.Cpu: Processor(dc); break;
            case WidgetKind.Power: Power(dc); break;
            case WidgetKind.Disk: Disk(dc); break;
            case WidgetKind.Shortcuts: Shortcuts(dc); break;
        }
    }

    private void Network(DrawingContext dc)
    {
        var active = state.Links?.Where(reading => reading.Link.Up).ToArray() ?? [];
        var notice = state.Links is not null ? state.LinkNotice : null;
        bool dropped = notice?.Connected == false;
        var primary = active.FirstOrDefault();
        var secondary = active.Skip(1).OrderByDescending(reading => reading.Link.Wireless).FirstOrDefault();
        bool twoPorts = secondary is not null || dropped && primary is not null;

        string? status = notice?.Message;
        if (notice?.Connected == true) status = status?.Split(" · ", 2)[0];
        if (dropped && active.Count(reading => !reading.Link.Wireless) > 0 && notice is not null)
            status = $"{notice.Name} dropped";

        if (primary is not null && !twoPorts)
        {
            // One link: traffic leads. The link rate sits in a compact badge under the numbers.
            var link = primary.Link;
            DrawPortIcon(dc, 14, link.Wireless, Signal(link), Housing(link));
            TrafficColumn(dc, 48, 3, "↓", primary.AvgDown, 19, 13, 9.5, 13, 46, 3,
                "#F0F5F9", "#9FB3C6", "#A9BAC8");
            TrafficColumn(dc, 148, 3, "↑", primary.AvgUp, 19, 13, 9.5, 13, 46, 3,
                "#F0F5F9", "#9FB3C6", "#A9BAC8");
            const double badgeX = 48, badgeY = 35, badgeWidth = 62, badgeHeight = 17;
            Box(dc, Housing(link), badgeX, badgeY, badgeWidth, badgeHeight, 5);
            Text(dc, PortLabel(link), badgeX, badgeY + 2, 9.5, Signal(link), badgeWidth, MonoFace, centered: true);
            if (status is not null)
                Text(dc, status, badgeX + badgeWidth + 8, badgeY + 3, 8.5, "#C3D0D9", 140, MonoFace);
            dc.DrawLine(new Pen(Ink("#56748796"), 1), new Point(14, 56.5), new Point(ActualWidth - 14, 56.5));
            return;
        }

        if (primary is not null) DrawPort(dc, primary.Link, 14, 112);
        else if (!dropped)
            Text(dc, state.Links is null ? "Network unavailable" : "No link", 16, 15, 16, "#F0B7AC", 230, DisplayFace);

        if (secondary is not null) DrawPort(dc, secondary.Link, 139, 110);
        else if (dropped)
        {
            double x = primary is null ? 14 : 139;
            DrawPortIcon(dc, x, false, "#F4A894", "#472B32", disconnected: true);
            Text(dc, "No link", x + 36, 11, 14, "#FFD5CA", 77, DisplayFace);
        }

        if (status is not null)
            Text(dc, status, 15, 39, 10, dropped ? "#FFB9AA" : "#C3D0D9", active.Length > 2 ? 205 : 234, MonoFace);
        else
        {
            var reporting = active.Where(reading => reading.AvgDown >= 0 && reading.AvgUp >= 0).ToArray();
            double down = reporting.Length > 0 ? reporting.Sum(reading => reading.AvgDown) : -1;
            double up = reporting.Length > 0 ? reporting.Sum(reading => reading.AvgUp) : -1;
            TrafficColumn(dc, 15, 38, "↓", down, 10.5, 10, 9, 12, 28, 3, "#E4ECF2", "#A9BAC8", "#9FB2C2");
            TrafficColumn(dc, 99, 38, "↑", up, 10.5, 10, 9, 12, 28, 3, "#E4ECF2", "#A9BAC8", "#9FB2C2");
        }
        if (active.Length > 2)
            Text(dc, $"+{active.Length - 2}", 224, 39, 10, "#C3D0D9", 28, MonoFace);
        dc.DrawLine(new Pen(Ink("#56748796"), 1), new Point(14, 56.5), new Point(ActualWidth - 14, 56.5));
    }

    private void DrawPort(DrawingContext dc, Link link, double x, double width)
    {
        DrawPortIcon(dc, x, link.Wireless, Signal(link), Housing(link));
        Text(dc, PortLabel(link), x + 36, 11, 14, Signal(link), width - 34, DisplayFace);
    }

    private static string Signal(Link link) => link.Wireless ? "#B6DBFF" : link.Speed switch
    {
        0 => "#BAC7D4",
        < 1_000_000_000 => "#FFD196",
        < 2_500_000_000 => "#9AEBC9",
        < 10_000_000_000 => "#9DDCFF",
        _ => "#DCC1FF",
    };

    private static string Housing(Link link) => link.Wireless ? "#263D56" : link.Speed switch
    {
        0 => "#323D4C",
        < 1_000_000_000 => "#4C382E",
        < 2_500_000_000 => "#23433F",
        < 10_000_000_000 => "#203F55",
        _ => "#3A3252",
    };

    private static string PortLabel(Link link) => link.Speed switch
    {
        0 => "Connected",
        >= 1_000_000 and < 1_000_000_000 when link.Wireless =>
            FormattableString.Invariant($"{link.Speed / 1_000_000d:0} Mbps"),
        _ => Link.Rate(link.Speed),
    };

    // Fixed-width columns keep the reading still while the digits change.
    private void TrafficColumn(DrawingContext dc, double x, double y, string arrow, double rate,
        double numberSize, double arrowSize, double unitSize, double arrowWidth, double numberWidth, double gap,
        string numberColor, string arrowColor, string unitColor)
    {
        var (number, unit) = Link.SplitRate(rate);
        Text(dc, arrow, x, y + (numberSize - arrowSize) * .55, arrowSize, arrowColor, arrowWidth + 4, MonoFace);
        double numberX = x + arrowWidth;
        Text(dc, number, numberX, y, numberSize, numberColor, numberWidth, DisplayFace, align: TextAlignment.Right);
        if (unit.Length > 0)
            Text(dc, unit, numberX + numberWidth + gap, y + (numberSize - unitSize) * .78, unitSize, unitColor, 34, MonoFace);
    }

    private static void DrawPortIcon(DrawingContext dc, double x, bool wireless, string signal, string housing,
        bool disconnected = false)
    {
        if (wireless)
        {
            dc.DrawEllipse(Ink(housing), null, new Point(x + 14, 24), 14, 12);
            DrawWirelessGlyph(dc, new Point(x + 14, 24), signal);
            return;
        }

        var port = new StreamGeometry();
        using (var geometry = port.Open())
        {
            geometry.BeginFigure(new Point(x + 1, 14), true, true);
            geometry.PolyLineTo([new Point(x + 27, 14), new Point(x + 27, 29), new Point(x + 21, 29),
                new Point(x + 21, 34), new Point(x + 7, 34), new Point(x + 7, 29), new Point(x + 1, 29)], true, false);
        }
        var pen = new Pen(Ink(signal), 1.25);
        dc.DrawGeometry(Ink(housing), pen, port);
        if (disconnected)
        {
            dc.DrawLine(pen, new Point(x + 11, 19), new Point(x + 17, 25));
            dc.DrawLine(pen, new Point(x + 11, 25), new Point(x + 17, 19));
        }
        else
        {
            var contacts = new Pen(Ink(signal), 1.5);
            for (int i = 0; i < 4; i++)
                dc.DrawLine(contacts, new Point(x + 8 + i * 4, 17.5), new Point(x + 8 + i * 4, 21.5));
        }
    }
    private static void DrawWirelessGlyph(DrawingContext dc, Point center, string color)
    {
        var pen = new Pen(Ink(color), 1.25);
        var waves = new StreamGeometry();
        using (var path = waves.Open())
        {
            for (int radius = 4; radius <= 7; radius += 3)
            {
                path.BeginFigure(new Point(center.X - radius, center.Y + 2 - radius * .58), false, false);
                path.QuadraticBezierTo(new Point(center.X, center.Y + 1 - radius * 1.5),
                    new Point(center.X + radius, center.Y + 2 - radius * .58), true, false);
            }
        }
        dc.DrawGeometry(null, pen, waves);
        dc.DrawEllipse(Ink(color), null, new Point(center.X, center.Y + 3), 1.4, 1.4);
    }

    private void Memory(DrawingContext dc)
    {
        Text(dc, "RAM USED", 13, 17, 9, "#DDC6AB", 106, MonoFace, centered: true);
        var memory = state.Memory;
        const double left = 14, top = 36, width = 103, height = 39;
        var chamber = new Rect(left, top, width, height);
        dc.DrawRoundedRectangle(Ink("#272931"), new Pen(Ink("#8A726A"), 1), chamber, 5, 5);
        string value = memory is null ? "—" : $"{MemoryReading.Gb(memory.Used)} GB";
        if (memory is not null)
        {
            // Fill the used share from the left, the way a normal memory gauge reads.
            double filled = width * Math.Clamp(memory.Percent / 100, 0, 1);
            dc.PushClip(new RectangleGeometry(chamber, 5, 5));
            dc.DrawRectangle(Ink(state.MemoryTight ? "#FFC3A2" : "#F1D1A6"), null,
                new Rect(left, top, filled, height));
            dc.Pop();
        }
        Box(dc, "#EE28252D", left + 13, 43, width - 26, 24, 4);
        Text(dc, value, left, 44, 16, "#F7DFC0", width, DisplayFace, centered: true);
        for (int i = 0; i <= 4; i++)
        {
            double x = left + width * i / 4;
            dc.DrawLine(new Pen(Ink("#C3A68E"), 1), new Point(x, 78), new Point(x, i % 2 == 0 ? 84 : 81));
            string label = i == 4 ? "100%" : (i * 25).ToString(CultureInfo.InvariantCulture);
            Text(dc, label, x - (i == 4 ? 18 : 2.5 * label.Length), 86, 8, "#DABEA8", 22, MonoFace);
        }
        if (memory is not null)
            Text(dc, $"{MemoryReading.Gb(memory.Available)} GB free", left, 99, 8.5,
                state.MemoryTight ? "#FFC3A2" : "#DABEA8", width, MonoFace, centered: true);
    }

    private void Processor(DrawingContext dc)
    {
        string tint = state.CpuBusy ? "#F5ACCB" : "#D3B9FF";
        var readings = state.CpuHistory.Reverse().Chunk(3).Select(group => group.Max()).Reverse().ToArray();
        const double left = 15, right = 116, top = 45, bottom = 84;
        const int bins = 20;
        double step = (right - left) / bins;
        var grid = new Pen(Ink("#516079"), 1);
        dc.DrawLine(grid, new Point(left, top), new Point(right, top));
        dc.DrawLine(grid, new Point(left, bottom), new Point(right, bottom));
        var middle = new Pen(Ink("#52627B"), 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(middle, new Point(left, (top + bottom) / 2), new Point(right, (top + bottom) / 2));

        for (int i = 0; i < readings.Length; i++)
        {
            double? sample = i == readings.Length - 1 ? state.Cpu : readings[i];
            if (sample is not double load) continue;
            double bar = Math.Max(1.5, (bottom - top) * Math.Clamp(load / 100, 0, 1));
            double x = left + step * (bins - readings.Length + i);
            string shade = i == readings.Length - 1 ? tint : load >= 85 ? "#E79FBF" : "#A584D8";
            Box(dc, shade, x, bottom - bar, step - 1.15, bar, .8);
        }

        Text(dc, "CPU", left, 20, 10, "#D7C5F7", 37, MonoFace);
        Text(dc, state.Cpu is double usage ? $"{usage:0}%" : "—",
            49, 9, 25, tint, 68, DisplayFace, centered: true);
        Text(dc, "60s ago", left, 89, 9, "#B6A7CE", 49, MonoFace);
        Text(dc, "Now", 98, 89, 9, "#B6A7CE", 20, MonoFace);
    }

    private void Power(DrawingContext dc)
    {
        var wattage = state.Power;
        dc.DrawLine(new Pen(Ink("#56748796"), 1), new Point(14, .5), new Point(ActualWidth - 14, .5));
        const double top = 15, bottom = 47;
        double edge = ActualWidth - 87;
        var history = state.PowerHistory.ToArray();
        double ceiling = Math.Max(100, Math.Ceiling(history.OfType<double>().DefaultIfEmpty().Max() / 100) * 100);
        if (history.Length > 0)
        {
            DrawHistory(dc, new Rect(16, top, edge - 16, bottom - top),
                history.Select(value => value * 100 / ceiling).ToArray(), "#D5D882", "#45B9B54A", "#47556565");
            Text(dc, $"{ceiling:0} W", 16, 3, 8, "#C9CDB5", 44, MonoFace);
        }
        Text(dc, wattage.Scope, 16, 49, 8, "#D3D4B2", 110, MonoFace);
        if (wattage.Watts is not double watts)
        {
            Text(dc, "—", edge + 14, 14, 23, "#F1ECA8", 66, DisplayFace);
            return;
        }

        double endpoint = bottom - (bottom - top) * Math.Clamp(watts / ceiling, 0, 1);
        var leader = new Pen(Ink("#AFB269"), 1);
        dc.DrawLine(leader, new Point(edge, endpoint), new Point(edge + 5, endpoint));
        dc.DrawLine(leader, new Point(edge + 5, endpoint), new Point(edge + 11, 29));
        dc.DrawEllipse(Ink("#F4F3AD"), null, new Point(edge, endpoint), 2.3, 2.3);
        Text(dc, $"{watts:0} W", edge + 14, 13, 21, "#F4F3AD", 71, DisplayFace);
    }
    private void Disk(DrawingContext dc)
    {
        dc.DrawLine(new Pen(Ink("#56748796"), 1), new Point(14, .5), new Point(ActualWidth - 14, .5));
        var disk = state.Disk;
        if (disk is null)
        {
            Text(dc, "DISK", 14, 12, 9, "#9FB7C6", 60, MonoFace);
            Text(dc, "unavailable", 14, 26, 9, "#8FA3B8", 120, MonoFace);
            return;
        }
        bool tight = disk.Percent >= 90;
        string accent = tight ? "#FFC3A2" : "#9DDCFF";
        const double chipWidth = 30;
        Box(dc, "#20333F", 14, 8, chipWidth, 17, 5);
        Text(dc, disk.Name, 14, 10, 9.5, accent, chipWidth, MonoFace, centered: true);
        Text(dc, "DISK", 50, 12, 9, "#9FB7C6", 22, MonoFace);
        Text(dc, $"{disk.Percent:0}%", 72, 6, 15, accent, 42, DisplayFace, align: TextAlignment.Right);
        Text(dc, "used", 121, 12, 9, "#8FA3B8", 28, MonoFace);
        Text(dc, $"{MemoryReading.Gb(disk.Free)} GB free", 150, 10, 9.5, "#CFE4EE", 100, MonoFace, align: TextAlignment.Right);
        const double barLeft = 14, barTop = 31, barHeight = 8;
        double barWidth = ActualWidth - 28;
        var track = new Rect(barLeft, barTop, barWidth, barHeight);
        dc.DrawRoundedRectangle(Ink("#233039"), null, track, 4, 4);
        double filled = barWidth * Math.Clamp(disk.Percent / 100, 0, 1);
        if (filled > 0)
        {
            dc.PushClip(new RectangleGeometry(track, 4, 4));
            dc.DrawRectangle(Ink(accent), null, new Rect(barLeft, barTop, filled, barHeight));
            dc.Pop();
        }
    }

    private void Shortcuts(DrawingContext dc)
    {
        Box(dc, "#E6171B27", 0, 0, ActualWidth, ActualHeight, 18);
        dc.DrawRoundedRectangle(null, new Pen(Ink("#896B82B3"), 1),
            new Rect(.5, .5, ActualWidth - 1, ActualHeight - 1), 18, 18);
        Text(dc, Profile.Name, 20, 16, 21, "#F4F3FF", face: DisplayFace);
        if (Profile.Entries.Length == 0)
        {
            Text(dc, "Choose a shortcut profile from the tray.", 22, 62, 13, "#D9DCEF", ActualWidth - 44);
            return;
        }
        for (int i = 0; i < Profile.Entries.Length; i++)
        {
            double y = 56 + 33 * i;
            var entry = Profile.Entries[i];
            Text(dc, entry.Action, 22, y + 3, 13, "#E8E8F5", ActualWidth - 177);
            double right = ActualWidth - 20;
            foreach (string key in entry.Keys.Reverse())
            {
                double width = Math.Max(25, key.Length * 7.5 + 14);
                Box(dc, "#39415D", right - width, y, width, 22, 5);
                Text(dc, key, right - width + (width - key.Length * 6.7) / 2, y + 3, 11, "#F9F8FF", face: MonoFace);
                right -= width + 4;
            }
        }
    }

    internal static void DrawHistory(DrawingContext dc, Rect graph, double?[] values, string line, string fill, string grid)
    {
        var guide = new Pen(Ink(grid), 1);
        foreach (double ratio in new[] { 0d, .5d, 1d })
        {
            double y = graph.Top + graph.Height * ratio;
            dc.DrawLine(guide, new Point(graph.Left, y), new Point(graph.Right, y));
        }
        var step = graph.Width / 59;
        for (int i = 0; i < values.Length;)
        {
            if (values[i] is null) { i++; continue; }
            int first = i;
            while (i + 1 < values.Length && values[i + 1] is not null) i++;
            Point Position(int index) => new(graph.Right - step * (values.Length - 1 - index),
                graph.Bottom - Math.Clamp(values[index]!.Value, 0, 100) * graph.Height / 100);
            if (i == first) dc.DrawEllipse(Ink(line), null, Position(i), 2, 2);
            else
            {
                var path = new StreamGeometry();
                using (var g = path.Open())
                {
                    g.BeginFigure(Position(first), false, false);
                    for (int k = first + 1; k <= i; k++) g.LineTo(Position(k), true, false);
                }
                var area = new StreamGeometry();
                using (var g = area.Open())
                {
                    g.BeginFigure(Position(first), true, true);
                    for (int k = first + 1; k <= i; k++) g.LineTo(Position(k), true, false);
                    g.LineTo(new Point(Position(i).X, graph.Bottom), true, false);
                    g.LineTo(new Point(Position(first).X, graph.Bottom), true, false);
                }
                dc.DrawGeometry(Ink(fill), null, area);
                dc.DrawGeometry(null, new Pen(Ink(line), 1.8), path);
            }
            i++;
        }
    }

    private static SolidColorBrush Ink(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static void Box(DrawingContext dc, string color, double x, double y, double width, double height, double radius) =>
        dc.DrawRoundedRectangle(Ink(color), null, new Rect(x, y, width, height), radius, radius);

    private void Text(DrawingContext dc, string value, double x, double y, double size, string color,
        double max = 400, Typeface? face = null, bool tabular = false, bool centered = false,
        TextAlignment align = TextAlignment.Left)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            tabular && face is null ? MonoFace : face ?? LabelFace, size, Ink(color), VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(4, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = centered ? TextAlignment.Center : align,
        };
        dc.DrawText(text, new Point(x, y));
    }
}



