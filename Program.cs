using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DeskCards;

internal record Shortcut(string Action, string[] Keys);
internal record ShortcutProfile(string Name, Shortcut[] Entries)
{
    private static Shortcut Key(string action, params string[] keys) => new(action, keys);
    internal static readonly ShortcutProfile Unknown = new("No profile for this app", []);
    internal static readonly ShortcutProfile Codex = new("Codex", [
        Key("Command menu", "Ctrl", "K"), Key("New chat", "Ctrl", "N"),
        Key("Toggle bottom panel", "Ctrl", "J"), Key("Find in chat", "Ctrl", "F"),
        Key("Keyboard shortcuts", "Ctrl", "/")]);
    internal static readonly ShortcutProfile Claude = new("Claude Desktop", [
        Key("Open Claude shortcut list", "Ctrl", "/")]);
    internal static readonly ShortcutProfile ClaudeCode = new("Claude Code", [
        Key("Switch models", "Alt", "P"), Key("Cycle permission modes", "Shift", "Tab"),
        Key("Cycle modes (legacy terminal)", "Alt", "M"), Key("Toggle fast mode", "Alt", "O")]);
}

internal sealed class LayoutSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Idle { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public int ActiveOpacity { get; set; } = 50;
    public int Scale { get; set; } = 100;
    public bool Desktop { get; set; }
    public bool HideMonitors { get; set; }
    public int IdleSeconds { get; set; } = 30;
    public string? Station { get; set; }
    public string? RackFeed { get; set; }
    public string? RackName { get; set; }
    public string? DriveHost { get; set; }
    public string[]? PullRequestOwners { get; set; }
    public bool Agents { get; set; }
    public string? AgentsView { get; set; }

    internal double BackdropOpacity(uint idleMilliseconds, bool hovering)
    {
        double active = Math.Clamp(ActiveOpacity, 30, 80) / 100d;
        if (hovering || idleMilliseconds >= 90_000) return .8;
        if (idleMilliseconds >= 45_000) return (active + .8) / 2;
        return active;
    }
}

internal sealed class WidgetHost
{
    internal const double BoardWidth = 264, BoardHeight = 276;
    private static readonly int[] ScaleChoices = [75, 100, 125, 150];
    private const uint HotKeyModifiers = 0x4003;
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskCards", "layout.json");
    private readonly Application app;
    private readonly MonitorState state;
    private readonly bool preview;
    private readonly bool inspect;
    private readonly StreamActivity? streamActivity;
    private readonly LayoutSettings layout;
    private readonly Window board;
    private readonly Border boardBackdrop;
    private readonly SolidColorBrush boardInk = new(Color.FromRgb(17, 21, 29));
    private double backdropTarget;
    private readonly Window guide;
    private Desk? desk;
    private readonly WidgetView[] meters;
    private readonly WidgetView shortcut;
    private readonly Forms.NotifyIcon tray;
    private Forms.ToolStripMenuItem? scaleMenu;
    private readonly DispatcherTimer sampling;
    private readonly DispatcherTimer interaction;
    private readonly HwndSource messageSource;
    private readonly bool hotKey;
    private readonly uint monitorKey;
    private ShortcutProfile? manualProfile;
    private Window? detail;
    private bool wasIdle;
    private bool idleOwnsBoard;
    private bool manuallyHidden;
    private bool streamHidden;
    private bool restoreAfterStream;
    private int quietTicks;

    internal WidgetHost(Application app, bool preview, bool inspect, bool primary)
    {
        this.app = app;
        this.preview = preview;
        this.inspect = inspect;
        streamActivity = preview ? null : new StreamActivity();
        state = preview ? MonitorState.Preview() : new MonitorState();
        PowerMonitor? power = null;
        layout = LoadLayout();
        boardInk.Opacity = backdropTarget = layout.BackdropOpacity(
            preview ? 90_000u : Native.IdleMilliseconds(), false);
        if (!preview) state.Update();
        var boardUi = MakeBoard(state, preview, out meters);
        var boardSurface = new Grid();
        boardSurface.Children.Add(boardUi);
        if (!preview) boardSurface.Children.Add(ControlBar());
        boardBackdrop = new Border { Background = boardInk, CornerRadius = new CornerRadius(7, 21, 7, 21), Child = boardSurface };
        board = Overlay("DeskCards monitors", BoardWidth, BoardHeight + (preview ? 34 : 0), boardBackdrop);
        ApplyScale();
        board.SourceInitialized += (_, _) => Native.HideFromTaskbar(new WindowInteropHelper(board).Handle);

        board.Topmost = layout.Topmost;
        board.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            idleOwnsBoard = false;
            try { board.DragMove(); SaveLayout(); } catch (InvalidOperationException) { }
        };
        board.MouseRightButtonUp += (_, _) => ShowDetails();

        shortcut = new WidgetView(WidgetKind.Shortcuts, state) { Width = 366, Height = 231 };
        guide = Overlay("DeskCards shortcuts", shortcut.Width, shortcut.Height, shortcut);
        guide.Topmost = true;
        guide.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(guide).Handle;
            Native.MakePassive(handle);
        };

        messageSource = new HwndSource(new HwndSourceParameters("DeskCards controls")
        {
            ParentWindow = new nint(-3), WindowStyle = 0, Width = 0, Height = 0,
        });
        messageSource.AddHook(Message);
        hotKey = Native.RegisterHotKey(messageSource.Handle, 1, HotKeyModifiers, 0xBF);
        monitorKey = Native.RegisterHotKey(messageSource.Handle, 2, HotKeyModifiers, 0x79) ? 0x79u :
            Native.RegisterHotKey(messageSource.Handle, 2, HotKeyModifiers, 0x7A) ? 0x7Au : 0;
        string toggle = monitorKey switch { 0x79 => "Ctrl+Alt+F10", 0x7A => "Ctrl+Alt+F11", _ => "" };
        boardBackdrop.ToolTip = new ToolTip
        {
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Background = new SolidColorBrush(Color.FromRgb(27, 35, 47)),
            Foreground = Brushes.White,
            Padding = new Thickness(10, 6, 10, 6),
            Content = monitorKey != 0 ? $"{toggle}  ·  Show / hide" : "Use DeskCards in the tray to show or hide",
        };
        ToolTipService.SetInitialShowDelay(boardBackdrop, 450);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(monitorKey != 0 ? $"Show / hide monitors ({toggle})" : "Show / hide monitors",
            null, (_, _) => ToggleMonitors());
        if (!preview)
        {
            var deskItem = new Forms.ToolStripMenuItem("Desktop") { Checked = layout.Desktop, CheckOnClick = true };
            deskItem.CheckedChanged += (_, _) =>
            {
                layout.Desktop = deskItem.Checked;
                if (layout.Desktop) StartDesk(); else { desk?.Dispose(); desk = null; }
                SaveLayout();
            };
            menu.Items.Add(deskItem);
            menu.Items.Add("Show the away view now", null, (_, _) => desk?.Rise());
            menu.Items.Add("Connect a calendar…", null, (_, _) => { if (CalendarAddresses.Ask()) desk?.RefreshCalendar(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        var idleItem = new Forms.ToolStripMenuItem("Come up over apps after 30 seconds idle")
        { Checked = layout.Idle, Enabled = !preview, CheckOnClick = true };
        idleItem.CheckedChanged += (_, _) => { layout.Idle = idleItem.Checked; SaveLayout(); };
        menu.Items.Add(idleItem);
        var topItem = new Forms.ToolStripMenuItem("Keep monitors above other windows")
        { Checked = layout.Topmost, CheckOnClick = true };
        topItem.CheckedChanged += (_, _) => { layout.Topmost = topItem.Checked; board.Topmost = layout.Topmost || idleOwnsBoard; SaveLayout(); };
        menu.Items.Add(topItem);
        var opacityMenu = new Forms.ToolStripMenuItem("Backdrop opacity while active");
        foreach (int percent in new[] { 30, 40, 50, 60, 70, 80 })
        {
            var choice = new Forms.ToolStripMenuItem($"{percent}%") { Checked = layout.ActiveOpacity == percent };
            choice.Click += (_, _) =>
            {
                layout.ActiveOpacity = percent;
                foreach (Forms.ToolStripMenuItem item in opacityMenu.DropDownItems)
                    item.Checked = ReferenceEquals(item, choice);
                SaveLayout();
                UpdateInteraction();
            };
            opacityMenu.DropDownItems.Add(choice);
        }
        menu.Items.Add(opacityMenu);
        scaleMenu = new Forms.ToolStripMenuItem("Card size");
        foreach (int percent in ScaleChoices)
        {
            var choice = new Forms.ToolStripMenuItem($"{percent}%") { Checked = NearestScale(layout.Scale) == percent, Tag = percent };
            choice.Click += (_, _) => SetScale(percent);
            scaleMenu.DropDownItems.Add(choice);
        }
        menu.Items.Add(scaleMenu);
        menu.Items.Add("Move monitors to primary screen", null, (_, _) =>
        {
            if (streamHidden) return;
            manuallyHidden = false;
            Place(board, false);
            ShowMonitors(false);
            SaveLayout();
        });
        menu.Items.Add("Monitor details", null, (_, _) => ShowDetails());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(hotKey ? "Toggle shortcuts (Ctrl+Alt+/)" : "Toggle shortcuts (hotkey unavailable)", null, (_, _) => ToggleGuide());
        var profiles = new Forms.ToolStripMenuItem("Shortcut profile");
        AddProfile("Follow active app", null);
        AddProfile("Codex", ShortcutProfile.Codex);
        AddProfile("Claude Desktop", ShortcutProfile.Claude);
        AddProfile("Claude Code in a terminal", ShortcutProfile.ClaudeCode);
        menu.Items.Add(profiles);
        menu.Items.Add("Exit DeskCards", null, (_, _) => app.Shutdown());

        tray = new Forms.NotifyIcon
        {
            Text = preview ? "DeskCards — sample data" : "DeskCards",
            Icon = System.Drawing.SystemIcons.Information,
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => ToggleMonitors();
        sampling = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        sampling.Tick += (_, _) =>
        {
            // Nothing shows these readings while the monitor cards are hidden, so leave the hardware alone.
            if (layout.HideMonitors && !board.IsVisible && detail?.IsVisible != true)
            {
                if (++quietTicks % 5 == 0) UpdateStreaming();
                return;
            }
            UpdateStreaming();
            if (!preview) state.Update();
            power ??= preview ? null : new PowerMonitor();
            if (power is not null) state.UpdatePower(power.Latest);
            if (board.IsVisible) RefreshMonitors();
            if (detail?.IsVisible == true) RefreshDetails();
        };
        interaction = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        interaction.Tick += (_, _) => UpdateInteraction();
        sampling.Start();
        interaction.Start();
        app.Exit += (_, _) =>
        {
            sampling.Stop(); interaction.Stop();
            power?.Dispose();
            if (hotKey) Native.UnregisterHotKey(messageSource.Handle, 1);
            if (monitorKey != 0) Native.UnregisterHotKey(messageSource.Handle, 2);
            messageSource.Dispose();
            tray.Dispose();
            menu.Dispose();
        };
        Place(board, !preview && !primary);
        KeepOnScreen();
        if (!preview && layout.Desktop) StartDesk();
        app.Exit += (_, _) => desk?.Dispose();
        manuallyHidden = layout.HideMonitors;
        UpdateStreaming(initial: true);
        if (!manuallyHidden) ShowMonitors(false);
        TraceGuide();

        void AddProfile(string label, ShortcutProfile? profile) =>
            profiles.DropDownItems.Add(label, null, (_, _) =>
            {
                manualProfile = profile;
                if (!guide.IsVisible) ToggleGuide();
                else RefreshGuide();
            });
    }

    private void StartDesk()
    {
        desk?.Dispose();
        var next = desk = new Desk(layout);
        // Explorer owns the desktop, and takes our window with it when it restarts. Come back once it has settled.
        next.Lost += async () =>
        {
            await System.Threading.Tasks.Task.Delay(4000);
            if (ReferenceEquals(desk, next) && layout.Desktop) StartDesk();
        };
        next.Show();
        if (streamHidden) next.SetVisible(false);
    }

    internal static FrameworkElement MakeBoard(MonitorState state, bool preview, out WidgetView[] views)
    {
        var layout = new StackPanel { Background = Brushes.Transparent };
        if (preview) layout.Children.Add(new TextBlock
        {
            Text = "SAMPLE DATA",
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(220, 24, 27, 38)),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11,
            Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        var network = new WidgetView(WidgetKind.Network, state) { Width = BoardWidth, Height = 57 };
        var cpu = new WidgetView(WidgetKind.Cpu, state) { Width = BoardWidth / 2, Height = 112 };
        var memory = new WidgetView(WidgetKind.Ram, state) { Width = BoardWidth / 2, Height = 112 };
        var disk = new WidgetView(WidgetKind.Disk, state) { Width = BoardWidth, Height = 48 };
        var power = new WidgetView(WidgetKind.Power, state) { Width = BoardWidth, Height = 59 };
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        strip.Children.Add(cpu);
        strip.Children.Add(memory);
        layout.Children.Add(network);
        layout.Children.Add(strip);
        layout.Children.Add(disk);
        layout.Children.Add(power);
        views = [network, memory, cpu, power, disk];
        return layout;
    }

    private FrameworkElement ControlBar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 34, 13, 0),
        };
        bar.Children.Add(TinyButton("\uE738", "Smaller", () => StepScale(-1)));
        bar.Children.Add(TinyButton("\uE710", "Larger", () => StepScale(1)));
        bar.Children.Add(TinyButton("\uE946", "Details", ShowDetails));
        return bar;
    }

    private static FrameworkElement TinyButton(string glyph, string tip, Action click)
    {
        var text = new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe UI Symbol"), FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(205, 218, 228)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Border
        {
            Width = 19, Height = 19, Margin = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), Opacity = 0.62,
            Child = text, ToolTip = tip, Cursor = Cursors.Hand, Focusable = false,
        };
        button.MouseEnter += (_, _) => button.Opacity = 1;
        button.MouseLeave += (_, _) => button.Opacity = 0.62;
        button.MouseLeftButtonDown += (_, e) => e.Handled = true;
        button.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return button;
    }

    private static int NearestScale(int percent) => ScaleChoices.OrderBy(c => Math.Abs(c - percent)).First();

    private void StepScale(int direction)
    {
        int index = Array.FindIndex(ScaleChoices, c => c == NearestScale(layout.Scale));
        SetScale(ScaleChoices[Math.Clamp(index + direction, 0, ScaleChoices.Length - 1)]);
    }

    private void SetScale(int percent)
    {
        int chosen = NearestScale(percent);
        if (layout.Scale == chosen) return;
        layout.Scale = chosen;
        ApplyScale();
        KeepOnScreen();
        SaveLayout();
        if (scaleMenu is not null)
            foreach (Forms.ToolStripMenuItem item in scaleMenu.DropDownItems)
                item.Checked = item.Tag is int value && value == chosen;
    }

    private void ApplyScale()
    {
        double scale = NearestScale(layout.Scale) / 100d;
        board.Width = BoardWidth * scale;
        board.Height = (BoardHeight + (preview ? 34 : 0)) * scale;
        boardBackdrop.LayoutTransform = new ScaleTransform(scale, scale);
    }

    private void KeepOnScreen()
    {
        Rect work = SystemParameters.WorkArea;
        bool onPrimary = board.Left >= work.Left && board.Left < work.Right && board.Top >= work.Top && board.Top < work.Bottom;
        if (!onPrimary) return;
        if (board.Left + board.Width > work.Right) board.Left = Math.Max(work.Left, work.Right - board.Width);
        if (board.Top + board.Height > work.Bottom) board.Top = Math.Max(work.Top, work.Bottom - board.Height);
    }

    private void UpdateInteraction()
    {
        if (streamHidden) return;
        uint idleMilliseconds = preview ? 0u : Native.IdleMilliseconds();
        bool idleNow = !preview && desk is null && idleMilliseconds >= 30_000;
        if (!manuallyHidden && layout.Idle && idleNow && !wasIdle)
        {
            if (!board.IsVisible || !board.Topmost) ShowMonitors(true);
            else Native.RaiseTopmost(new WindowInteropHelper(board).Handle);
        }
        if ((!idleNow || !layout.Idle) && idleOwnsBoard)
        {
            board.Hide();
            board.Topmost = layout.Topmost;
            idleOwnsBoard = false;
        }
        wasIdle = idleNow;
        double goal = layout.BackdropOpacity(preview ? 90_000u : idleMilliseconds, board.IsMouseOver);
        if (backdropTarget != goal)
        {
            double from = boardInk.Opacity;
            backdropTarget = goal;
            boardInk.BeginAnimation(Brush.OpacityProperty, null);
            boardInk.Opacity = goal;
            if (SystemParameters.ClientAreaAnimation)
            {
                boardInk.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(from, goal,
                    TimeSpan.FromMilliseconds(goal < from ? 260 : 620), FillBehavior.Stop)
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                });
            }
            TraceGuide();
        }
        if (guide.IsVisible) RefreshGuide();
    }

    private void UpdateStreaming(bool initial = false)
    {
        bool active = streamActivity?.IsActive() == true;
        if (active == streamHidden) return;
        streamHidden = active;
        desk?.SetVisible(!active);
        if (active)
        {
            restoreAfterStream = initial || (board.IsVisible && !idleOwnsBoard);
            idleOwnsBoard = false;
            board.Hide();
            guide.Hide();
            detail?.Hide();
        }
        else
        {
            wasIdle = false;
            if (restoreAfterStream && !manuallyHidden)
            {
                var handle = new WindowInteropHelper(board).Handle;
                if (handle != 0 && !Native.IsOnMonitor(handle)) Place(board, false);
                ShowMonitors(false);
            }
            restoreAfterStream = false;
        }
        TraceGuide();
    }

    private nint Message(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != 0x0312) return 0;
        if (w == 1) { ToggleGuide(); handled = true; }
        if (w == 2) { ToggleMonitors(); handled = true; }
        return 0;
    }

    private static Window Overlay(string title, double width, double height, FrameworkElement content) => new()
    {
        Title = title, Width = width, Height = height, Content = content,
        ShowActivated = false,
        ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
        AllowsTransparency = true, Background = Brushes.Transparent, UseLayoutRounding = true,
    };

    private void ShowMonitors(bool idle)
    {
        if (streamHidden) return;
        idleOwnsBoard = idle;
        board.Topmost = idle || layout.Topmost;
        RefreshMonitors();
        board.Show();
        var handle = new WindowInteropHelper(board).Handle;
        Native.HideFromTaskbar(handle);
        if (board.Topmost) Native.RaiseTopmost(handle);
    }

    private void ToggleMonitors()
    {
        if (streamHidden) return;
        manuallyHidden = board.IsVisible;
        if (manuallyHidden) { board.Hide(); idleOwnsBoard = false; }
        else ShowMonitors(false);
        TraceGuide();
    }

    private void ToggleGuide()
    {
        if (streamHidden) return;
        if (guide.IsVisible) { guide.Hide(); TraceGuide(); return; }
        PlaceGuide();
        RefreshGuide();
        guide.Show();
        TraceGuide();
    }

    private void RefreshGuide()
    {
        var profile = manualProfile ?? (Native.ForegroundProcess() switch
        {
            "codex" => ShortcutProfile.Codex,
            "claude" => ShortcutProfile.Claude,
            _ => ShortcutProfile.Unknown,
        });
        if (shortcut.Profile == profile) return;
        shortcut.Profile = profile;
        guide.Height = shortcut.Height = profile.Entries.Length == 0 ? 104 : 67 + 33 * profile.Entries.Length;
        AutomationProperties.SetName(shortcut, profile.Name + " " +
            string.Join("; ", profile.Entries.Select(k => $"{k.Action}: {string.Join("+", k.Keys)}")));
        shortcut.InvalidateVisual();
        TraceGuide();
    }

    private void RefreshMonitors()
    {
        string network = state.Links is null ? "Reading unavailable" :
            string.Join(", ", state.Links.Where(l => l.Link.Up).Select(l => $"{l.Link.Kind} {l.Link.LinkRate}"));
        if (network.Length == 0) network = "No active adapters";
        if (state.Links is not null && state.LinkNotice is { } notice) network += ". " + notice.Message;
        if (state.Links?.FirstOrDefault(l => l.Link.Up && l.AvgDown >= 0) is { } traffic)
            network += $". Down {Link.ShortRate(traffic.AvgDown)}, up {Link.ShortRate(traffic.AvgUp)}";
        AutomationProperties.SetName(meters[0], "Network. " + network);
        AutomationProperties.SetName(meters[1], state.Memory is { } m
            ? $"RAM: {MemoryReading.Gb(m.Used)} GB used, {MemoryReading.Gb(m.Available)} GB free" : "RAM unavailable");
        AutomationProperties.SetName(meters[2], state.Cpu is { } c ? $"CPU: {c:0} percent" : "CPU unavailable");
        AutomationProperties.SetName(meters[3], state.Power.Watts is { } watts
            ? $"Power: {watts:0} watts. {state.Power.Scope}" : "Power unavailable");
        AutomationProperties.SetName(meters[4], state.Disk is { } disk
            ? $"Disk {disk.Name}: {MemoryReading.Gb(disk.Used)} GB used, {MemoryReading.Gb(disk.Free)} GB free, {disk.Percent:0} percent used"
            : "Disk unavailable");
        foreach (var meter in meters) meter.InvalidateVisual();
    }

    private void ShowDetails()
    {
        if (streamHidden) return;
        if (detail is null)
        {
            var detailText = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22), Foreground = Brushes.White };
            detail = new Window
            {
                Title = preview ? "DeskCards details — sample data" : "DeskCards details",
                Width = 480, Height = 540, MinWidth = 360, MinHeight = 240, ShowInTaskbar = false,
                Background = new SolidColorBrush(Color.FromRgb(23, 29, 39)),
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new ScrollViewer { Content = detailText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
            detail.SourceInitialized += (_, _) => Native.HideFromTaskbar(new WindowInteropHelper(detail).Handle);
            detail.Closed += (_, _) => detail = null;
        }
        RefreshDetails();
        detail.Show();
        detail.Activate();
    }

    private void RefreshDetails()
    {
        if (detail?.Content is not ScrollViewer { Content: TextBlock text }) return;
        var history = state.Changes.Count == 0 ? "No link changes during this session." :
            string.Join("\n", state.Changes.Select(c => $"{c.At:H:mm:ss}  {c.Name}   {c.Message}"));
        string network = state.Links is null ? "Reading unavailable" : state.Links.Count == 0 ? "No wired or Wi-Fi adapters detected" :
            string.Join("\n", state.Links.Select(r => $"{r.Link.Name} ({r.Link.Kind})   " +
                (r.Link.Up ? (r.Link.Speed == 0 ? "Link up" : r.Link.LinkRate) + $"   ↓ {Link.ShortRate(r.AvgDown)}   ↑ {Link.ShortRate(r.AvgUp)}" : "Disconnected")));
        string memory = state.Memory is { } m
            ? $"{MemoryReading.Gb(m.Used)} of {MemoryReading.Gb(m.Total)} GB used · {MemoryReading.Gb(m.Available)} GB available\nLast minute peak {state.RecentMemoryPeak:0}%"
            : "Reading unavailable";
        string disk = state.Disk is { } d
            ? $"{d.Label} · {MemoryReading.Gb(d.Used)} of {MemoryReading.Gb(d.Total)} GB used · {MemoryReading.Gb(d.Free)} GB free ({d.Percent:0}%)"
            : "Reading unavailable";
        string power = state.Power.Watts is { } watts
            ? $"{watts:0.0} W · {state.Power.Scope}\nCPU package {FormatWatts(state.Power.CpuWatts)} · NVIDIA GPU {FormatWatts(state.Power.GpuWatts)}"
            : "Reading unavailable";
        text.Text = $"NETWORK\n{network}\n\nLINK CHANGES\n{history}\n\n" +
            $"MEMORY\n{memory}\n\nDISK\n{disk}\n\nCPU\n{state.Cpu?.ToString("0") ?? "—"}% busy · last minute peak {state.RecentCpuPeak:0}%\n\nPOWER\n{power}";

        static string FormatWatts(double? watts) => watts is { } value ? $"{value:0.0} W" : "unavailable";
    }

    private void Place(Window window, bool restore)
    {
        Rect primary = SystemParameters.WorkArea;
        window.Left = window == board ? primary.Left + 80 : primary.Right - window.Width - 38;
        window.Top = primary.Top + 46;
        // The tray command resets placement if a saved monitor is no longer present.
        if (restore && layout.Left is double x && layout.Top is double y && double.IsFinite(x) && double.IsFinite(y))
        {
            var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            Rect visible = Rect.Intersect(new Rect(x, y, window.Width, window.Height), virtualScreen);
            // Keep a saved position only when a usable part of the window is still on an active display.
            if (!visible.IsEmpty && visible.Width >= 48 && visible.Height >= 32)
            {
                window.Left = x;
                window.Top = y;
            }
        }
    }

    private void PlaceGuide()
    {
        var foreground = Native.GetForegroundWindow();
        var screen = foreground != 0 ? Forms.Screen.FromHandle(foreground) : Forms.Screen.PrimaryScreen;
        var area = screen?.WorkingArea ?? default;
        uint dpi = foreground != 0 ? Native.GetDpiForWindow(foreground) : 0;
        double scale = dpi == 0 ? 1 : dpi / 96d;
        if (area.Width == 0) Place(guide, false);
        else
        {
            double left = area.Left / scale + 32;
            guide.Left = board.IsVisible && Math.Abs(board.Left - left) < board.Width
                ? area.Right / scale - guide.Width - 32 : left;
            guide.Top = area.Top / scale + 42;
        }
    }

    private void TraceGuide()
    {
        if (!inspect) return;
        var handle = new WindowInteropHelper(guide).Handle;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(SettingsPath)!, "guide-inspect.json"),
            JsonSerializer.Serialize(new { hotKey, visible = guide.IsVisible, handle = (long)handle,
                profile = shortcut.Profile.Name, foreground = Native.ForegroundProcess(),
                boardVisible = board.IsVisible, monitorKey, manuallyHidden, streamHidden,
                boardStyle = Native.WindowStyle(new WindowInteropHelper(board).Handle),
                backdropTarget, idleMilliseconds = Native.IdleMilliseconds() }));
    }

    private static LayoutSettings LoadLayout()
    {
        try { return JsonSerializer.Deserialize<LayoutSettings>(File.ReadAllText(SettingsPath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private void SaveLayout()
    {
        if (preview) return;
        try
        {
            layout.Left = board.Left;
            layout.Top = board.Top;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath + ".tmp", JsonSerializer.Serialize(layout));
            File.Move(SettingsPath + ".tmp", SettingsPath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Tick; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint flags);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    internal static bool IsOnMonitor(nint hwnd) => MonitorFromWindow(hwnd, 0) != 0;

    internal static void RaiseTopmost(nint hwnd) => SetWindowPos(hwnd, new nint(-1), 0, 0, 0, 0, 0x13);

    internal static uint IdleMilliseconds() => (uint)Math.Min(IdleWatch.Milliseconds, uint.MaxValue);

    internal static uint SystemIdleMilliseconds()
    {
        LastInput input = new() { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input)) return 0;
        // Injected input can be stamped slightly ahead of the clock. That is activity, not weeks of idling.
        int idle = unchecked(Environment.TickCount - (int)input.Tick);
        return idle is < 0 and > -60_000 ? 0 : unchecked((uint)idle);
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    /// <summary>True when the window in front belongs to a process this one isn't allowed to look into.</summary>
    internal static bool ForegroundIsElevated()
    {
        nint front = GetForegroundWindow();
        if (front == 0 || GetWindowThreadProcessId(front, out uint id) == 0) return false;
        nint process = OpenProcess(0x1000, false, id);
        if (process == 0) return true;
        bool readable = OpenProcessToken(process, 8, out nint token);
        if (readable) CloseHandle(token);
        CloseHandle(process);
        return !readable;
    }

    internal static string? ForegroundProcess()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || GetWindowThreadProcessId(foreground, out uint pid) == 0 || pid == 0) return null;
        try { using var process = Process.GetProcessById((int)pid); return process.ProcessName.ToLowerInvariant(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static long WindowStyle(nint hwnd) => (long)GetWindowLongPtr(hwnd, -20);

    internal static void HideFromTaskbar(nint hwnd) =>
        SetWindowLongPtr(hwnd, -20, (GetWindowLongPtr(hwnd, -20) & ~0x00040000) | 0x00000080);

    internal delegate void WinEvent(nint hook, uint what, nint hwnd, int item, int child, uint thread, uint time);
    [DllImport("user32.dll")] internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent call, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint which);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, System.Text.StringBuilder name, int size);

    internal static bool DesktopIsAbove(nint hwnd)
    {
        nint desktop = FindWindow("Progman", null);
        if (desktop == 0) return false;
        for (nint w = GetWindow(hwnd, 3); w != 0; w = GetWindow(w, 3)) if (w == desktop) return true;
        return false;
    }

    internal static bool DesktopIsInFront()
    {
        var name = new System.Text.StringBuilder(64);
        GetClassName(GetForegroundWindow(), name, 64);
        return name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    // Windows ignores a plain request to go to the top from a program in the background. Passing through topmost works.
    internal static void LiftAboveDesktop(nint hwnd)
    {
        RaiseTopmost(hwnd);
        SetWindowPos(hwnd, new nint(-2), 0, 0, 0, 0, 0x0013);
    }

    // Owned by the desktop, a window never falls behind it on its own. Win+D still does it: see Desk.FollowDesktop.
    internal static void RestOnDesktop(nint hwnd) => SetWindowLongPtr(hwnd, -8, FindWindow("Progman", null));

    internal static void SendToBottom(nint hwnd) => SetWindowPos(hwnd, 1, 0, 0, 0, 0, 0x0013);

    internal static void DropToBottom(nint hwnd)
    {
        SetWindowPos(hwnd, new nint(-2), 0, 0, 0, 0, 0x0013);
        SendToBottom(hwnd);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Box { internal int Left, Top, Right, Bottom; }
    private delegate bool WindowCheck(nint hwnd, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCheck check, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Box box);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("gdi32.dll")] private static extern int GetRgnBox(nint region, out Box box);
    [DllImport("gdi32.dll")] private static extern int OffsetRgn(nint region, int x, int y);
    [DllImport("gdi32.dll")] internal static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] internal static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] internal static extern int CombineRgn(nint into, nint a, nint b, int how);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")] internal static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")] internal static extern uint RegisterWindowMessage(string name);

    /// <summary>True when the windows above this one leave no more than a sliver of it showing.</summary>
    internal static bool IsCovered(nint window)
    {
        if (!GetWindowRect(window, out var mine)) return false;
        nint left = CreateRectRgn(0, 0, 0, 0);
        if (GetWindowRgn(window, left) == 0) { DeleteObject(left); return false; }
        OffsetRgn(left, mine.Left, mine.Top);
        // EnumWindows goes from the top down, so everything before this window is above it.
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == window) return false;
            // See-through overlays let clicks pass, and cloaked windows belong to another desktop.
            if (!IsWindowVisible(hwnd) || (WindowStyle(hwnd) & 0x20) != 0 || !GetWindowRect(hwnd, out var b)) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            nint over = CreateRectRgn(b.Left, b.Top, b.Right, b.Bottom);
            CombineRgn(left, left, over, 4);
            DeleteObject(over);
            return true;
        }, 0);
        int kind = GetRgnBox(left, out var rest);
        DeleteObject(left);
        return kind <= 1 || rest.Right - rest.Left < 60 || rest.Bottom - rest.Top < 60;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? title);

    internal static void MakePassive(nint hwnd) =>
        SetWindowLongPtr(hwnd, -20, (GetWindowLongPtr(hwnd, -20) & ~0x00040000) | 0x080000A0);
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--check") return Check();
        bool preview = args.Contains("--preview");
        if (args.Length == 2 && args[0] == "--sample-png")
        {
            RenderSample(args[1]);
            return 0;
        }
        using var lockInstance = new System.Threading.Mutex(true,
            preview ? @"Local\DeskCardsSample" : @"Local\DeskCards", out bool first);
        if (!first) return 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        new WidgetHost(app, preview, args.Contains("--inspect"), args.Contains("--primary"));
        return app.Run();
    }

    private static int Check()
    {
        using var sensors = new PowerSensors();
        sensors.Read();
        var state = new MonitorState();
        state.Update();
        System.Threading.Thread.Sleep(1200);
        state.Update();
        state.UpdatePower(sensors.Read());
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            cpuPercent = state.Cpu,
            memory = state.Memory,
            disk = state.Disk,
            power = state.Power,
            streamActive = new StreamActivity().IsActive(),
            links = state.Links?.Select(r => new { r.Link.Name, r.Link.Kind, r.Link.Up, r.Link.Receive, r.Link.Transmit, trafficDown = r.Down, trafficUp = r.Up, avgDown = r.AvgDown, avgUp = r.AvgUp }),
            sampleTransitions = new[] { "wifi", "fallback", "no-link", "restored" }.Select(scenario =>
            {
                var sample = MonitorState.Preview(scenario);
                return new { scenario, active = sample.Links!.Where(r => r.Link.Up).Select(r => r.Link.Kind),
                    notice = sample.LinkNotice?.Message, history = sample.Changes.Select(change => change.Message) };
            }),
        }));
        return state.Cpu is not null && state.Memory is not null && state.Links is not null ? 0 : 1;
    }

    private static void RenderSample(string path)
    {
        var samples = MonitorState.Preview("gigabit");
        var board = WidgetHost.MakeBoard(samples, true, out _);
        var composition = new DockPanel
        {
            Width = 600, Height = 360, LastChildFill = false,
            Background = new LinearGradientBrush(Color.FromRgb(29, 37, 52), Color.FromRgb(53, 46, 67), 30),
        };
        var sampleStrip = new Border
        {
            Child = board, Background = new SolidColorBrush(Color.FromArgb(226, 17, 21, 29)),
            CornerRadius = new CornerRadius(7, 21, 7, 21),
            Margin = new Thickness(24, 25, 22, 20), VerticalAlignment = VerticalAlignment.Top,
        };
        var linkExamples = new StackPanel { Margin = new Thickness(0, 25, 24, 0) };
        foreach (string scenario in new[] { "both", "fast", "fallback", "no-link" })
            linkExamples.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(226, 17, 21, 29)),
                CornerRadius = new CornerRadius(5, 14, 5, 14),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new WidgetView(WidgetKind.Network, MonitorState.Preview(scenario)) { Width = WidgetHost.BoardWidth, Height = 57 },
            });
        composition.Children.Add(sampleStrip);
        composition.Children.Add(linkExamples);
        composition.Measure(new Size(composition.Width, composition.Height));
        composition.Arrange(new Rect(new Size(composition.Width, composition.Height)));
        composition.UpdateLayout();
        var screenshot = new RenderTargetBitmap((int)composition.Width * 2, (int)composition.Height * 2,
            192, 192, PixelFormats.Pbgra32);
        screenshot.Render(composition);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(screenshot));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}








