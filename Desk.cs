using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace DeskCards;

/// <summary>
/// The big desktop: one see-through window over the primary monitor's work area, drawn by the page in web/.
/// It rests on the desktop, below every app and unmoved by Win+D. When the PC goes idle it comes up over
/// the apps, and the first touch of the mouse or keyboard puts it back.
/// </summary>
internal sealed class Desk : Form
{
    private const int LayoutWidth = 3072;
    private static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskCards");
    private static readonly uint TaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

    private enum Mode { Resting, Away, Leaving, Welcome }

    private readonly LayoutSettings layout;
    private readonly Feeds feeds;
    private readonly Timer timer = new() { Interval = 250 };
    private CoreWebView2Controller? view;
    private Mode mode = Mode.Resting;
    private bool pageReady, covered, wanted = true, closing;
    private int ticks;
    private long changed;
    private bool lifted;
    private nint frontHook;
    private readonly Native.WinEvent frontChanged;
    private double[][] cards = [];
    private double[]? island;

    /// <summary>Raised when Windows destroys the window under us, as it does when Explorer restarts.</summary>
    internal event Action? Lost;

    internal Desk(LayoutSettings layout)
    {
        this.layout = layout;
        Text = "DeskCards desktop";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = Screen.PrimaryScreen!.WorkingArea;
        feeds = new Feeds(layout, Post);
        timer.Tick += (_, _) => Tick();
        frontChanged = (_, _, _, _, _, _, _) => FollowDesktop();
    }

    // No redirection bitmap: the page's own transparency goes straight to the desktop behind it.
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x00200000 | 0x00000080 | 0x08000000; // NOREDIRECTIONBITMAP, TOOLWINDOW, NOACTIVATE
            return p;
        }
    }

    protected override bool ShowWithoutActivation => true;
    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.RestOnDesktop(Handle);
        Native.SendToBottom(Handle);
        IdleWatch.Attach(Handle);
        frontHook = Native.SetWinEventHook(3, 3, 0, frontChanged, 0, 0, 0); // the window in front changed
        Shape();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        timer.Stop();
        pageReady = false;
        IdleWatch.Detach();
        Native.UnhookWinEvent(frontHook);
        base.OnHandleDestroyed(e);
        if (!closing) Lost?.Invoke();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Native.SendToBottom(Handle);
        try { await OpenPage(); }
        catch (Exception x) when (x is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException)
        {
            if (closing) return;
            Trace.WriteLine(x);
            MessageBox.Show("DeskCards couldn't start its desktop view. " + x.Message, "DeskCards");
            Hide();
        }
    }

    private async Task OpenPage()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Data, "WebView"));
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.DefaultBackgroundColor = Color.Transparent;
        view = await environment.CreateCoreWebView2ControllerAsync(Handle, options);
        view.ShouldDetectMonitorScaleChanges = false;
        Fit();
        var core = view.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.WebMessageReceived += (_, m) => Receive(m.WebMessageAsJson);
        core.NewWindowRequested += (_, n) => n.Handled = true;
        core.NavigationStarting += (_, n) => n.Cancel = !n.Uri.StartsWith("https://desk.invalid/", StringComparison.Ordinal);
        core.ProcessFailed += (_, f) =>
        {
            // WebView2 restarts its other processes itself, and the page carries on.
            if (f.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) { pageReady = false; core.Reload(); }
            else if (f.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) { pageReady = false; BeginInvoke(() => Lost?.Invoke()); }
        };
        core.SetVirtualHostNameToFolderMapping("desk.invalid", Path.Combine(AppContext.BaseDirectory, "web"),
            CoreWebView2HostResourceAccessKind.Deny);
        core.Navigate("https://desk.invalid/index.html");
        timer.Start();
    }

    private void Fit()
    {
        if (view is null) return;
        view.RasterizationScale = Math.Max(0.5, ClientSize.Width / (double)LayoutWidth);
        view.Bounds = ClientRectangle;
    }

    // ---- talking to the page

    private void Post(string message)
    {
        if (closing || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => Post(message)); } catch (InvalidOperationException) { } return; }
        if (pageReady) view?.CoreWebView2.PostWebMessageAsJson(message);
    }

    private void SetPage(string name) => Post(JsonSerializer.Serialize(new { t = "mode", v = name }));

    private void Receive(string json)
    {
        using var document = JsonDocument.Parse(json);
        var m = document.RootElement;
        switch (m.GetProperty("t").GetString())
        {
            case "ready":
                pageReady = true;
                covered = false;
                if (mode != Mode.Resting) Settle();
                feeds.Start();
                feeds.Replay();
                break;
            case "shape":
                cards = m.GetProperty("cards").Deserialize<double[][]>() ?? [];
                island = m.GetProperty("island").Deserialize<double[]>();
                Shape();
                break;
            case "settled" when mode == Mode.Welcome:
                Settle();
                break;
            case "open" when Uri.TryCreate(m.GetProperty("url").GetString(), UriKind.Absolute, out var url) && url.Scheme is "https" or "http":
                try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                catch (Win32Exception) { }
                break;
        }
    }

    // ---- resting, coming up, going back

    private void Tick()
    {
        // Whatever happens to the page, never stay over the apps.
        if (mode is Mode.Leaving or Mode.Welcome && Environment.TickCount64 - changed > 30_000 || mode == Mode.Away && !pageReady) Settle();
        FollowDesktop();
        if (!wanted || !pageReady) return;
        long idle = IdleWatch.Milliseconds;
        if (mode == Mode.Resting && layout.Idle && idle >= layout.IdleSeconds * 1000L && IdleWatch.ScreenIsFree()) Rise();
        else if (mode == Mode.Away && idle < Environment.TickCount64 - changed) GoBack();
        else if (mode == Mode.Away && !IdleWatch.ScreenIsFree(ignoreVideo: true)) { SetPage("rest"); Settle(); }
        if (mode == Mode.Resting && ++ticks % 4 == 0) LookForCover();
    }

    internal void Rise()
    {
        if (mode != Mode.Resting || !pageReady) return;
        mode = Mode.Away;
        changed = Environment.TickCount64;
        Uncover(false);
        Shape();
        Native.RaiseTopmost(Handle);
        SetPage("away");
    }

    private async void GoBack()
    {
        if (mode != Mode.Away) return;
        mode = Mode.Leaving;
        changed = Environment.TickCount64;
        SetPage("leaving");
        await Task.Delay(180);
        if (closing || mode != Mode.Leaving) return;
        mode = Mode.Welcome;
        Shape();
        SetPage("desk");
    }

    private void Settle()
    {
        mode = Mode.Resting;
        Shape();
        Native.DropToBottom(Handle);
    }

    internal void Wake() { if (mode == Mode.Away) GoBack(); }

    internal void SetVisible(bool on)
    {
        if (wanted == on) return;
        wanted = on;
        if (!on) { Settle(); SetPage("rest"); Uncover(true); }
        Visible = on;
        if (on) { Uncover(false); Native.SendToBottom(Handle); }
    }

    /// <summary>Cuts the window down to its cards, so a click between them reaches the desktop.</summary>
    private void Shape()
    {
        if (!IsHandleCreated) return;
        if (mode is Mode.Away or Mode.Leaving) { Native.SetWindowRgn(Handle, 0, true); return; }
        nint region = Native.CreateRectRgn(0, 0, 0, 0);
        foreach (var c in mode == Mode.Welcome ? island is null ? [] : [island] : cards)
        {
            if (c.Length != 5) continue;
            int round = (int)c[4] * 2;
            nint card = Native.CreateRoundRectRgn((int)c[0], (int)c[1], (int)(c[0] + c[2]) + 1, (int)(c[1] + c[3]) + 1, round, round);
            Native.CombineRgn(region, region, card, 2);
            Native.DeleteObject(card);
        }
        Native.SetWindowRgn(Handle, region, true); // Windows owns the region from here
    }

    /// <summary>
    /// Win+D brings the wallpaper up over everything, this window included, though the wallpaper owns it.
    /// Go up with it, and back under the apps when one of them comes to the front again.
    /// </summary>
    private void FollowDesktop()
    {
        if (closing || !wanted || mode != Mode.Resting || !IsHandleCreated) return;
        if (Native.DesktopIsAbove(Handle)) { Native.LiftAboveDesktop(Handle); lifted = true; Uncover(false); }
        else if (lifted && !Native.DesktopIsInFront()) { Native.SendToBottom(Handle); lifted = false; }
    }

    private void LookForCover() => Uncover(Native.IsCovered(Handle));

    /// <summary>Under other windows the page stops drawing and the GPU stops being read.</summary>
    private void Uncover(bool hidden)
    {
        feeds.Watching = !hidden;
        if (covered == hidden) return;
        covered = hidden;
        Post(JsonSerializer.Serialize(new { t = "covered", v = hidden }));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF && IdleWatch.Read(m.LParam)) Wake();
        else if (m.Msg == 0x007E || m.Msg == 0x001A && m.WParam == 0x2F) BeginInvoke(Refit); // display or work area changed
        else if (m.Msg == TaskbarCreated) BeginInvoke(() => { Native.RestOnDesktop(Handle); if (mode == Mode.Resting) Native.SendToBottom(Handle); });
        base.WndProc(ref m);
    }

    private void Refit()
    {
        if (closing || Screen.PrimaryScreen is not { } screen || Bounds == screen.WorkingArea) return;
        Bounds = screen.WorkingArea;
        Fit();
    }

    internal void RefreshCalendar() => feeds.RefreshCalendar();

    protected override void Dispose(bool disposing)
    {
        closing = true;
        if (disposing)
        {
            timer.Dispose();
            feeds.Dispose();
            view?.Close();
            view = null;
        }
        base.Dispose(disposing);
    }
}
