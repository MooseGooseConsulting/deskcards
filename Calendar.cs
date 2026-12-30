using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;

namespace DeskCards;

/// <summary>Reads private iCalendar addresses and spells out every event from yesterday to a week ahead.</summary>
internal static class CalendarReader
{
    private static readonly string[] Colors = ["#b7a0ff", "#79dcb8", "#efd070", "#ff8ba4", "#86cdea", "#e6a3e0", "#c3d97a"];

    internal static async Task<object[]> Read(HttpClient http, string[] addresses, CancellationToken stop)
    {
        var calendars = await Task.WhenAll(addresses.Select(a => http.GetStringAsync(a, stop)));
        return [.. calendars.SelectMany((text, i) => Events(text, Colors[i % Colors.Length], DateTime.Today))
            .DistinctBy(e => (e.Title, e.Start, e.End))
            .Select(e => new { id = $"{e.Id} {e.Start:O}", title = e.Title, start = e.Start, end = e.End, color = e.Color, location = e.Location, allDay = e.AllDay })];
    }

    internal record Entry(string Id, string Title, DateTimeOffset Start, DateTimeOffset End, string Color, string? Location, bool AllDay);

    internal static IEnumerable<Entry> Events(string text, string color, DateTime today)
    {
        var calendar = Ical.Net.Calendar.Load(text);
        if (calendar is null) yield break;
        var from = new CalDateTime(today.AddDays(-1).ToUniversalTime(), "UTC");
        var to = new CalDateTime(today.AddDays(8).ToUniversalTime(), "UTC");
        foreach (var occurrence in Ical.Net.CollectionExtensions.TakeWhileBefore(calendar.GetOccurrences<CalendarEvent>(from), to))
        {
            if (occurrence.Source is not CalendarEvent e || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            var start = Local(occurrence.Period.StartTime);
            var end = occurrence.Period.EffectiveEndTime is { } until ? Local(until) : start;
            if (end > start) yield return new(e.Uid ?? "", string.IsNullOrWhiteSpace(e.Summary) ? "Untitled" : e.Summary, start, end, color, e.Location, !occurrence.Period.StartTime.HasTime);
        }
    }

    private static DateTimeOffset Local(CalDateTime t) => t.HasTime && !t.IsFloating
        ? new DateTimeOffset(t.AsUtc).ToLocalTime() : new DateTimeOffset(DateTime.SpecifyKind(t.Value, DateTimeKind.Local));
}

/// <summary>A private calendar address works like a password, so it is kept in Windows Credential Manager.</summary>
internal static class CalendarAddresses
{
    private const string Target = "DeskCards calendar";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        internal uint Flags, Type; internal string TargetName; internal string? Comment; internal long LastWritten;
        internal uint BlobSize; internal nint Blob; internal uint Persist, AttributeCount; internal nint Attributes;
        internal string? TargetAlias; internal string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CredReadW")] private static extern bool CredRead(string target, uint type, uint flags, out nint credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CredWriteW", SetLastError = true)] private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CredDeleteW")] private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(nint credential);

    internal static string[] Load()
    {
        if (!CredRead(Target, 1, 0, out nint found)) return [];
        try
        {
            var c = Marshal.PtrToStructure<Credential>(found);
            return Split(Marshal.PtrToStringUni(c.Blob, (int)c.BlobSize / 2));
        }
        finally { CredFree(found); }
    }

    private static string[] Split(string text) => [.. text.Split(['\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
        .Select(a => a.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https" + a[6..] : a)
        .Where(a => Uri.TryCreate(a, UriKind.Absolute, out var u) && u.Scheme == "https")];

    private static void Save(string[] addresses)
    {
        if (addresses.Length == 0) { CredDelete(Target, 1, 0); return; }
        byte[] bytes = Encoding.Unicode.GetBytes(string.Join('\n', addresses));
        nint blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential { Type = 1, TargetName = Target, UserName = "calendar", Blob = blob, BlobSize = (uint)bytes.Length, Persist = 2 };
            if (!CredWrite(ref c, 0)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    /// <summary>Asks for the addresses. Returns true when they changed.</summary>
    internal static bool Ask()
    {
        using var form = new Form
        {
            Text = "Connect a calendar", ClientSize = new(620, 270), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false, MinimizeBox = false, AutoScaleMode = AutoScaleMode.Dpi, Font = new("Segoe UI", 10),
        };
        var say = new Label
        {
            Bounds = new(18, 14, 584, 92),
            Text = "Paste your calendar's private address, one per line.\n\nIn Google Calendar: Settings, pick the calendar on the left, then copy \"Secret address in iCal format\". It is kept in Windows Credential Manager.",
        };
        var box = new TextBox { Bounds = new(18, 112, 584, 96), Multiline = true, AcceptsReturn = true, Text = string.Join("\r\n", Load()) };
        var save = new Button { Text = "Save", Bounds = new(412, 222, 90, 34), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Bounds = new(512, 222, 90, 34), DialogResult = DialogResult.Cancel };
        form.Controls.AddRange([say, box, save, cancel]);
        form.CancelButton = cancel;
        form.FormClosing += (_, e) =>
        {
            if (form.DialogResult != DialogResult.OK || box.Text.Trim().Length == 0 || Split(box.Text).Length > 0) return;
            MessageBox.Show(form, "That isn't a calendar address. It should start with https://.", "Connect a calendar");
            e.Cancel = true;
        };
        if (form.ShowDialog() != DialogResult.OK) return false;
        Save(Split(box.Text));
        return true;
    }
}
