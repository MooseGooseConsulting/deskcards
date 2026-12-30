using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DeskCards;

internal sealed record TodoItem(string Title, string Detail, DateTimeOffset? Since)
{
    internal int? Days(DateTime today) => Since is { } since
        ? Math.Max(0, (today.Date - since.ToLocalTime().Date).Days) : null;
}

/// <summary>What the card knows: the last list it read, and whether that list can still be trusted.</summary>
internal sealed record TodoList(TodoItem[] Items, int Total, bool Stale, bool Reached, DateTime ReadAt)
{
    internal static readonly TodoList Loading = new([], 0, false, true, default);

    internal static TodoList Parse(string json, DateTime now)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = root.GetProperty("items").EnumerateArray().Select(item => new TodoItem(
            Text(item, "title"), Text(item, "detail"),
            DateTimeOffset.TryParse(Text(item, "since"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var since) ? since : null))
            .Where(item => item.Title.Length > 0)
            .OrderBy(item => item.Since ?? DateTimeOffset.MaxValue).ToArray();
        // No source means the sender has gone quiet, which is different from an empty list.
        var sources = root.TryGetProperty("sources", out var list) ? list.EnumerateArray().ToArray() : [];
        bool stale = sources.Length == 0 || sources.Any(source => Text(source, "status") != "fresh");
        return new TodoList(items, items.Length, stale, true, now);
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim() : "";

    internal static TodoList Sample(DateTime now) => new([
        new("Renew the passport", "Photos are done. Fill in the form, then book the earliest appointment before the spring trip.", now.AddDays(-58)),
        new("Pick a dentist and book a cleaning", "Two offices nearby take the plan. Call the one with Saturday hours first.", now.AddDays(-37)),
        new("Send the lease back", "Initial page four and sign the last page.", now.AddDays(-16)),
        new("Order the bike rack", "Measure the hitch before choosing a size.", now.AddDays(-5)),
    ], 4, false, true, now);
}

internal sealed class TodoFeed(Uri address)
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Reads the feed. On failure the last list stays and is marked as not reached.</summary>
    internal async Task<TodoList> Read(TodoList last)
    {
        try { return TodoList.Parse(await Client.GetStringAsync(address), DateTime.Now); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException or InvalidOperationException)
        {
            return last with { Reached = false };
        }
    }
}

/// <summary>
/// One to-do is written out large; the rest are lines that start the day they opened and run to today.
/// </summary>
internal sealed class TodoView : FrameworkElement
{
    internal const double CardWidth = 460;
    private const int MaxRows = 6;
    private const double Pad = 30, HeroTop = 28, ChartTop = 232, RowHeight = 50, AxisHeight = 34, FootHeight = 42;
    private const double PlotRight = CardWidth - 74;
    private static readonly FontFamily Outfit = new(new Uri("pack://application:,,,/"), "./Fonts/#Outfit");
    private static readonly Typeface Body = new(Outfit, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Strong = new(Outfit, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Color Mint = Rgb(0x88EFD2), Amber = Rgb(0xFFB454), Cream = Rgb(0xF8F4EB),
        Mist = Rgb(0xC6D5DC), Slate = Rgb(0xA3B7C1), Night = Rgb(0x06090C), Line = Rgb(0xB0C8CB);

    // Runs 0 to 1 after the selection moves, so the old and new items cross-fade.
    private static readonly DependencyProperty ShiftProperty = DependencyProperty.Register("Shift", typeof(double),
        typeof(TodoView), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    private TodoList list = TodoList.Loading;
    private ImageSource? texture;
    private int selected, previous;
    private bool pinned;
    internal double Backdrop { get; set; } = .74;

    internal TodoView()
    {
        Width = CardWidth;
        Height = HeightFor(0);
    }

    internal bool Pinned => pinned;
    private int Rows => Math.Min(list.Items.Length, MaxRows);
    private static double HeightFor(int rows) => rows == 0 ? 168 : ChartTop + rows * RowHeight + AxisHeight + FootHeight;

    internal void Show(TodoList next)
    {
        string? title = selected < Rows ? list.Items[selected].Title : null;
        bool same = Rows > 0 && next.Items.SequenceEqual(list.Items) && next.ReadAt.Date == list.ReadAt.Date;
        list = next;
        selected = previous = Math.Max(0, Array.FindIndex(list.Items, 0, Rows, item => item.Title == title));
        Height = HeightFor(Rows);
        if (!same) texture = null;
        AutomationProperties.SetName(this, Rows == 0 ? EmptyText().Title : "Needs you. " +
            string.Join("; ", list.Items.Take(Rows).Select(item => $"{item.Title}, {Age(item)}")));
        InvalidateVisual();
    }

    internal void Next()
    {
        if (!pinned && Rows > 1) Select((selected + 1) % Rows);
    }

    private void Select(int row)
    {
        if (row == selected) return;
        previous = selected;
        selected = row;
        DoubleAnimation? fade = SystemParameters.ClientAreaAnimation
            ? new(0, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } } : null;
        if (fade is not null) Timeline.SetDesiredFrameRate(fade, 30);
        BeginAnimation(ShiftProperty, fade);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int row = (int)Math.Floor((e.GetPosition(this).Y - ChartTop) / RowHeight);
        pinned = true;
        if (row >= 0 && row < Rows) Select(row);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        pinned = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var card = new Rect(.5, .5, ActualWidth - 1, ActualHeight - 1);
        dc.DrawRoundedRectangle(Ink(Night, Backdrop), new Pen(Ink(Line, .2), 1), card, 22, 22);
        dc.PushClip(new RectangleGeometry(card, 22, 22));
        if (Rows == 0) Empty(dc);
        else
        {
            double shift = (double)GetValue(ShiftProperty);
            if (shift < 1 && previous < Rows) Hero(dc, previous, 1 - Math.Min(1, shift * 2.2), 0);
            Hero(dc, selected, shift, (1 - shift) * 7);
            Chart(dc, shift);
        }
        Foot(dc);
        dc.Pop();
    }

    private void Hero(DrawingContext dc, int index, double opacity, double drop)
    {
        var item = list.Items[index];
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(0, drop));
        double x = Spaced(dc, $"{index + 1:00}", Pad, HeroTop, 10.5, Ink(Mint), 1.6);
        x = Spaced(dc, "/", x + 14, HeroTop, 10.5, Ink(Mint, .7), 1.6);
        Spaced(dc, "NEEDS YOU", x + 14, HeroTop, 10.5, Ink(Mint), 1.6);

        const double width = CardWidth - Pad * 2;
        // A short title gets one big line; a long one gets two smaller ones.
        double size = 40;
        while (size > 31 && Lines(item.Title, size, width) > 1) size -= 1;
        while (size > 22 && Lines(item.Title, size, width) > 2) size -= 1;
        var title = Write(item.Title, size, Ink(Cream), Strong, width, 2);
        title.LineHeight = size * 1.14;
        double y = HeroTop + 21;
        dc.DrawText(title, new Point(Pad - 1, y));
        y += title.Height + 6;
        var age = Write(Age(item), 15, Ink(Mist), Body, width, 1);
        dc.DrawText(age, new Point(Pad, y));
        if (item.Since is { } since)
        {
            double after = Pad + age.WidthIncludingTrailingWhitespace;
            dc.DrawText(Write("/", 15, Ink(Slate), Body, 20, 1), new Point(after + 12, y));
            dc.DrawText(Write("since " + since.ToLocalTime().ToString("MMMM d", CultureInfo.CurrentCulture), 15, Ink(Mist), Body, width, 1),
                new Point(after + 30, y));
        }
        y += age.Height + 9;
        int lines = Math.Max(1, (int)((ChartTop - 14 - y) / 19.5));
        var detail = Write(item.Detail, 14.5, Ink(Mist), Body, width, lines);
        detail.LineHeight = 19.5;
        dc.DrawText(detail, new Point(Pad, y));
        dc.Pop();
        dc.Pop();
    }

    private int Lines(string value, double size, double width) => (int)Math.Round(
        Write(value, size, Brushes.White, Strong, width, 9).Height / Write("A", size, Brushes.White, Strong, width, 1).Height);

    private void Chart(DrawingContext dc, double shift)
    {
        double bottom = ChartTop + Rows * RowHeight;
        double span = Span();
        double X(double days) => PlotRight - (PlotRight - Pad) * Math.Min(days, span) / span;

        // Today: the amber line everything runs into.
        var warmth = new LinearGradientBrush(Alpha(Amber, 0), Alpha(Amber, .17), 0);
        dc.DrawRectangle(warmth, null, new Rect(PlotRight - 64, ChartTop, 64, bottom - ChartTop));
        double step = new double[] { 1, 2, 5, 10, 20, 30, 60, 90, 180, 365 }.First(size => size >= span / 4 || size == 365);
        var grid = new Pen(Ink(Line, .1), 1);
        for (double days = step; days < span; days += step)
        {
            dc.DrawLine(grid, new Point(X(days), ChartTop), new Point(X(days), bottom));
            Spaced(dc, $"{days:0}D", X(days), bottom + 9, 9, Ink(Slate), 1, center: true);
        }

        dc.DrawImage(texture ??= Flatten(Texture(X)), new Rect(0, 0, ActualWidth, ActualHeight));
        for (int i = 0; i < Rows; i++)
        {
            double lit = i == selected ? shift : i == previous ? 1 - shift : 0;
            if (selected == previous && i == selected) lit = 1;
            Row(dc, list.Items[i], ChartTop + i * RowHeight, X, lit);
        }

        dc.DrawLine(new Pen(Ink(Amber, .95), 1.2), new Point(PlotRight, ChartTop - 2), new Point(PlotRight, bottom));
        var tip = new StreamGeometry();
        using (var path = tip.Open())
        {
            path.BeginFigure(new Point(PlotRight - 4, ChartTop - 4), true, true);
            path.PolyLineTo([new Point(PlotRight + 4, ChartTop - 4), new Point(PlotRight, ChartTop + 2)], false, false);
        }
        dc.DrawGeometry(Ink(Amber), null, tip);
        Spaced(dc, "TODAY", PlotRight, bottom + 9, 9, Ink(Amber), 1.2, center: true);
    }

    private void Row(DrawingContext dc, TodoItem item, double top, Func<double, double> x, double lit)
    {
        double y = top + 30;
        dc.DrawText(Write(item.Title, 14, Ink(Blend(Mist, Cream, lit)), lit > .5 ? Strong : Body, PlotRight - Pad - 12, 1),
            new Point(Pad, top + 4));
        dc.DrawLine(new Pen(Ink(Line, .12), 1), new Point(Pad, y), new Point(PlotRight, y));
        if (item.Days(DateTime.Now) is not { } days) return;

        double start = x(days);
        var trace = new LinearGradientBrush(Alpha(Mint, .62 + .38 * lit), Alpha(Mint, .34 + .5 * lit), 0);
        if (PlotRight - start > .5)
            dc.DrawRectangle(trace, null, new Rect(start, y - .8 - .3 * lit, PlotRight - start, 1.6 + .6 * lit));
        Glow(dc, new Point(start, y), 13 + 13 * lit, Mint, .34 + .36 * lit);
        dc.DrawEllipse(Ink(Mint), null, new Point(start, y), 3.4 + .8 * lit, 3.4 + .8 * lit);
        dc.DrawEllipse(Ink(Colors.White, .6 + .4 * lit), null, new Point(start, y), 1.5, 1.5);
        if (lit > 0) dc.DrawEllipse(null, new Pen(Ink(Mint, .75 * lit), 1), new Point(start, y), 8.5, 8.5);

        var count = Write(days.ToString(CultureInfo.CurrentCulture), 17, Ink(Blend(Mist, Cream, lit)), Strong, 44, 1);
        dc.DrawText(count, new Point(PlotRight + 14, y - count.Height / 2));
        Spaced(dc, "D", PlotRight + 16 + count.Width, y - 3.5, 9, Ink(Slate), 0);
    }

    // Dust and contour lines hang under each line, thickest where it is brightest. Seeded, so it never flickers.
    private Drawing Texture(Func<double, double> x)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var random = new Random(41);
            var dust = Enumerable.Range(1, 5).Select(level => Ink(level % 2 == 0 ? Rgb(0x8FE3F2) : Mint, level * .19)).ToArray();
            for (int i = 0; i < Rows; i++)
            {
                if (list.Items[i].Days(DateTime.Now) is not { } days) continue;
                double start = x(days), y = ChartTop + i * RowHeight + 30, length = PlotRight - start, depth = RowHeight - 28;
                if (length < 1) continue;
                var fade = new LinearGradientBrush(Alpha(Mint, .2), Alpha(Mint, 0), 90);
                dc.DrawRectangle(fade, null, new Rect(start, y, length, depth));
                for (int contour = 1; contour <= 4; contour++)
                {
                    var wave = new StreamGeometry();
                    using (var path = wave.Open())
                    {
                        path.BeginFigure(new Point(start, y + contour * 2.2), false, false);
                        for (double step = 4; step <= length; step += 4)
                            path.LineTo(new Point(start + step, y + contour * (3.3 + Math.Sin((start + step) * .045 + i * 1.7) * 1.1)), true, true);
                    }
                    dc.DrawGeometry(null, new Pen(Ink(Mint, .2 - contour * .035), .6), wave);
                }
                for (int grain = 0; grain < length * 2.2; grain++)
                {
                    double fall = Math.Pow(random.NextDouble(), 2.4);
                    double size = .32 + random.NextDouble() * .5;
                    var brush = dust[(int)Math.Clamp((1 - fall) * 5 * random.NextDouble(), 0, 4)];
                    dc.DrawEllipse(brush, null, new Point(start + random.NextDouble() * length, y + 1 + fall * depth), size, size);
                }
            }
        }
        drawing.Freeze();
        return drawing;
    }

    // The dust is thousands of dots. Drawing it once to a picture keeps the cross-fade cheap.
    private System.Windows.Media.Imaging.BitmapSource Flatten(Drawing drawing)
    {
        double scale = Math.Max(2, VisualTreeHelper.GetDpi(this).DpiScaleX);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawDrawing(drawing);
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * scale), (int)(ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    private (string Title, string Detail) EmptyText() =>
        !list.Reached ? ("Can't reach your list", "It tries again every minute.")
        : list.ReadAt == default ? ("Reading your list", "")
        : list.Stale ? ("No list right now", "The computer that sends it has gone quiet.")
        : ("You're clear", "Nothing is waiting on you.");

    private void Empty(DrawingContext dc)
    {
        var (title, detail) = EmptyText();
        Spaced(dc, "NEEDS YOU", Pad, HeroTop, 10.5, Ink(Mint), 1.6);
        dc.DrawText(Write(title, 29, Ink(Cream), Strong, CardWidth - Pad * 2, 1), new Point(Pad - 1, HeroTop + 20));
        dc.DrawText(Write(detail, 14, Ink(Mist), Body, CardWidth - Pad * 2, 1), new Point(Pad, HeroTop + 61));
    }

    private void Foot(DrawingContext dc)
    {
        double top = ActualHeight - FootHeight, middle = top + FootHeight / 2;
        dc.DrawLine(new Pen(Ink(Line, .16), 1), new Point(0, top), new Point(ActualWidth, top));
        bool good = list.Reached && !list.Stale;
        var color = good ? Mint : Amber;
        Glow(dc, new Point(Pad + 3, middle), 9, color, .5);
        dc.DrawEllipse(Ink(color), null, new Point(Pad + 3, middle), 2.6, 2.6);
        string at = list.ReadAt == default ? "" : list.ReadAt.ToString("t", CultureInfo.CurrentCulture);
        string text = list.ReadAt == default ? "Connecting"
            : !list.Reached ? $"Can't reach the list. Last read {at}"
            : list.Stale ? "This list may be out of date" : $"Up to date at {at}";
        var status = Write(text, 12.5, Ink(Mist), Body, 270, 1);
        dc.DrawText(status, new Point(Pad + 16, middle - status.Height / 2));
        if (Rows == 0) return;
        string total = list.Total > Rows ? $"{Rows} of {list.Total} open" : $"{list.Total} open";
        var count = Write(total, 12.5, Ink(Mist), Body, 110, 1);
        dc.DrawText(count, new Point(CardWidth - Pad - count.Width, middle - count.Height / 2));
    }

    private double Span() => Math.Max(7, list.Items.Take(Rows).Max(item => item.Days(DateTime.Now) ?? 0));

    private static string Age(TodoItem item) => item.Days(DateTime.Now) switch
    {
        null => "No start date",
        0 => "Opened today",
        1 => "Open 1 day",
        { } days => $"Open {days} days",
    };

    private FormattedText Write(string value, double size, Brush brush, Typeface face, double width, int lines) =>
        new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = width, MaxLineCount = lines, Trimming = TextTrimming.WordEllipsis };

    // WPF has no letter-spacing, so labels are placed one character at a time. Returns the right edge.
    private double Spaced(DrawingContext dc, string value, double x, double y, double size, Brush brush, double gap, bool center = false)
    {
        var glyphs = value.Select(letter => Write(letter.ToString(), size, brush, Mono, 40, 1)).ToArray();
        double Advance(FormattedText glyph) => glyph.WidthIncludingTrailingWhitespace + gap;
        if (center) x -= (glyphs.Sum(Advance) - gap) / 2;
        foreach (var glyph in glyphs) { dc.DrawText(glyph, new Point(x, y)); x += Advance(glyph); }
        return x - gap;
    }

    private static void Glow(DrawingContext dc, Point center, double radius, Color color, double strength)
    {
        var brush = new RadialGradientBrush { GradientStops = {
            new GradientStop(Alpha(color, strength), 0), new GradientStop(Alpha(color, strength * .32), .4), new GradientStop(Alpha(color, 0), 1) } };
        brush.Freeze();
        dc.DrawEllipse(brush, null, center, radius, radius);
    }

    private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static Color Alpha(Color color, double alpha) => Color.FromArgb((byte)Math.Round(255 * Math.Clamp(alpha, 0, 1)), color.R, color.G, color.B);
    private static Color Blend(Color from, Color to, double amount) => Color.FromRgb(
        (byte)(from.R + (to.R - from.R) * amount), (byte)(from.G + (to.G - from.G) * amount), (byte)(from.B + (to.B - from.B) * amount));
    private static SolidColorBrush Ink(Color color, double alpha = 1)
    {
        var brush = new SolidColorBrush(Alpha(color, alpha));
        brush.Freeze();
        return brush;
    }
}

/// <summary>The to-do window: rests on the desktop behind other windows and comes forward when the PC is idle.</summary>
internal sealed class TodoCard
{
    private readonly TodoView view = new();
    private readonly LayoutSettings layout;
    private readonly Action save;
    private readonly TodoFeed? feed;
    private readonly System.Windows.Threading.DispatcherTimer reading = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly System.Windows.Threading.DispatcherTimer turning = new() { Interval = TimeSpan.FromSeconds(20) };
    private TodoList list = TodoList.Loading;
    private bool busy, forward;

    internal Window Window { get; }

    internal TodoCard(Window window, LayoutSettings layout, Uri? address, Action save)
    {
        Window = window;
        this.layout = layout;
        this.save = save;
        feed = address is null ? null : new TodoFeed(address);
        view.Backdrop = Math.Clamp(layout.TodoOpacity, 30, 95) / 100d;
        window.Content = view;
        window.SizeToContent = SizeToContent.WidthAndHeight;
        window.Topmost = false;
        window.SourceInitialized += (_, _) =>
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Native.HideFromTaskbar(handle);
            Native.RestOnDesktop(handle);
        };
        window.MouseLeftButtonDown += (_, _) =>
        {
            try { window.DragMove(); } catch (InvalidOperationException) { return; }
            layout.TodoLeft = window.Left;
            layout.TodoTop = window.Top;
            save();
        };
        Rect work = SystemParameters.WorkArea;
        window.Left = layout.TodoLeft ?? work.Right - TodoView.CardWidth - 28;
        window.Top = layout.TodoTop ?? work.Top + 28;
        reading.Tick += async (_, _) => await Read();
        turning.Tick += (_, _) => view.Next();
    }

    internal async void Start()
    {
        view.Show(list);
        Window.Show();
        Native.SendToBottom(new System.Windows.Interop.WindowInteropHelper(Window).Handle);
        reading.Start();
        turning.Start();
        await Read();
    }

    internal void Stop() { reading.Stop(); turning.Stop(); }

    internal void SetVisible(bool visible)
    {
        if (visible) Window.Show(); else Window.Hide();
    }

    internal void ComeForward(bool idle)
    {
        if (idle == forward) return;
        forward = idle;
        Window.Topmost = idle;
        if (!idle) Native.SendToBottom(new System.Windows.Interop.WindowInteropHelper(Window).Handle);
    }

    private async Task Read()
    {
        if (busy) return;
        busy = true;
        try { list = feed is null ? TodoList.Sample(DateTime.Now) : await feed.Read(list); }
        finally { busy = false; }
        view.Show(list);
    }
}
