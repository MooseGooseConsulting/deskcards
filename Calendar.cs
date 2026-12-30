using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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

    /// <summary>Reads each address on its own, so one that fails leaves the others showing. Throws only when all of them fail.</summary>
    internal static async Task<object[]> Read(HttpClient http, string[] addresses, CancellationToken stop)
    {
        var today = DateTime.Today;
        var calendars = await Task.WhenAll(addresses.Select(async (address, i) =>
        {
            try { return (Entry[]?)[.. Events(await http.GetStringAsync(address, stop), Colors[i % Colors.Length], today)]; }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                // Only the kind of failure: a message can repeat the address.
                Trace.WriteLine($"calendar {i + 1}: {e.GetType().Name}");
                return null;
            }
        }));
        if (addresses.Length > 0 && calendars.All(c => c is null)) throw new HttpRequestException("No calendar could be read.");
        return [.. calendars.SelectMany(c => c ?? [])
            .DistinctBy(e => (e.Title, e.Start, e.End))
            .Select(e => new { id = $"{e.Id} {e.Start:O}", title = e.Title, start = e.Start, end = e.End, color = e.Color, location = e.Location, allDay = e.AllDay })];
    }

    internal record Entry(string Id, string Title, DateTimeOffset Start, DateTimeOffset End, string Color, string? Location, bool AllDay);

    internal static IEnumerable<Entry> Events(string text, string color, DateTime today)
    {
        var calendar = Ical.Net.Calendar.Load(text);
        if (calendar is null) yield break;
        DateTimeOffset first = OnThisClock(today.AddDays(-1)), after = OnThisClock(today.AddDays(8));
        // Ical.Net compares an all-day date with these as if it were UTC, so ask for a day more each side and trim below.
        var from = new CalDateTime(first.UtcDateTime.AddDays(-1), "UTC");
        var to = new CalDateTime(after.UtcDateTime.AddDays(1), "UTC");
        foreach (var occurrence in Ical.Net.CollectionExtensions.TakeWhileBefore(calendar.GetOccurrences<CalendarEvent>(from), to))
        {
            if (occurrence.Source is not CalendarEvent e || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            var start = Local(occurrence.Period.StartTime);
            var end = occurrence.Period.EffectiveEndTime is { } until ? Local(until) : start;
            if (end > start && end > first && start < after) yield return new(e.Uid ?? "", string.IsNullOrWhiteSpace(e.Summary) ? "Untitled" : e.Summary, start, end, color, e.Location, !occurrence.Period.StartTime.HasTime);
        }
    }

    private static DateTimeOffset Local(CalDateTime t) => t.HasTime && !t.IsFloating
        ? new DateTimeOffset(t.AsUtc).ToLocalTime() : OnThisClock(t.Value);

    /// <summary>A date, or a time with no zone, read on this PC's clock.</summary>
    private static DateTimeOffset OnThisClock(DateTime t) => new(DateTime.SpecifyKind(t, DateTimeKind.Local));
}

/// <summary>A private calendar address works like a password, so it is kept in Windows Credential Manager.</summary>
internal static class CalendarAddresses
{
    private const string Target = "DeskCards calendar";
    private const int Limit = 2560; // CRED_MAX_CREDENTIAL_BLOB_SIZE, in bytes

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

    internal static string[] Load(string target = Target) => Split(Read(target) ?? "");

    /// <summary>The text of a generic credential, or null when there is none.</summary>
    internal static string? Read(string target)
    {
        if (!CredRead(target, 1, 0, out nint found)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(found);
            var bytes = new byte[c.BlobSize];
            Marshal.Copy(c.Blob, bytes, 0, bytes.Length);
            return Decode(bytes);
        }
        finally { CredFree(found); }
    }

    private static string[] Words(string text) => text.Split(['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    internal static string[] Split(string text) => [.. Words(text)
        .Select(a => a.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ? "https" + a[6..] : a)
        .Where(a => Uri.TryCreate(a, UriKind.Absolute, out var u) && u.Scheme == "https")];

    /// <summary>What is wrong with the typed text, or null when it can be saved. Never repeats an address.</summary>
    internal static string? Problem(string text)
    {
        string[] addresses = Split(text);
        if (addresses.Length != Words(text).Length) return "One of those isn't a calendar address. Each should start with https://.";
        int size = Blob(addresses).Length;
        return size <= Limit ? null
            : $"Those addresses are too long to keep together: they take {size} bytes and Windows Credential Manager holds {Limit}. Remove one or more.";
    }

    // UTF-8 fits twice as many addresses as the UTF-16 that earlier versions wrote.
    private static byte[] Blob(string[] addresses) => Encoding.UTF8.GetBytes(string.Join('\n', addresses));

    // Text starting "h\0" is UTF-16: an address begins with plain letters.
    internal static string Decode(byte[] blob) => (blob is [_, 0, ..] ? Encoding.Unicode : Encoding.UTF8).GetString(blob);

    internal static void Save(string[] addresses, string target = Target)
    {
        if (addresses.Length == 0) { CredDelete(target, 1, 0); return; }
        byte[] bytes = Blob(addresses);
        nint blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential { Type = 1, TargetName = target, UserName = "calendar", Blob = blob, BlobSize = (uint)bytes.Length, Persist = 2 };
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
            if (form.DialogResult != DialogResult.OK || Problem(box.Text) is not { } problem) return;
            MessageBox.Show(form, problem, "Connect a calendar");
            e.Cancel = true;
        };
        if (form.ShowDialog() != DialogResult.OK) return false;
        try { Save(Split(box.Text)); }
        catch (Win32Exception e)
        {
            MessageBox.Show($"Windows Credential Manager didn't save the addresses. {e.Message}", "Connect a calendar");
            return false;
        }
        return true;
    }
}
