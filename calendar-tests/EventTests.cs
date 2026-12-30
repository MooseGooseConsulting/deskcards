using System;
using System.Linq;
using DeskCards;
using Xunit;

namespace DeskCards.Tests;

/// <summary>Invented events in the shapes Google Calendar exports them.</summary>
public class EventTests
{
    // A Friday, two days before the United States moves its clocks. The window is 11 to 19 March inclusive.
    private static readonly DateTime Today = new(2027, 3, 12);

    internal static string Ics(params string[] events) => string.Join("\r\n",
        ["BEGIN:VCALENDAR", "PRODID:-//Google Inc//Google Calendar 70.9054//EN", "VERSION:2.0", "CALSCALE:GREGORIAN",
         "BEGIN:VTIMEZONE", "TZID:America/New_York",
         "BEGIN:DAYLIGHT", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0400", "TZNAME:EDT", "DTSTART:19700308T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", "END:DAYLIGHT",
         "BEGIN:STANDARD", "TZOFFSETFROM:-0400", "TZOFFSETTO:-0500", "TZNAME:EST", "DTSTART:19701101T020000", "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "END:STANDARD",
         "END:VTIMEZONE", .. events, "END:VCALENDAR", ""]);

    internal static string Event(string uid, string title, params string[] lines) =>
        string.Join("\r\n", ["BEGIN:VEVENT", .. lines, "DTSTAMP:20270101T000000Z", $"UID:{uid}@example.com", $"SUMMARY:{title}", "END:VEVENT"]);

    private static CalendarReader.Entry[] Read(params string[] events) =>
        [.. CalendarReader.Events(Ics(events), "#fff", Today).OrderBy(e => e.Start)];

    private static DateTimeOffset Utc(int day, int hour, int minute = 0) => new(2027, 3, day, hour, minute, 0, TimeSpan.Zero);
    private static DateTimeOffset Midnight(int day) => new(new DateTime(2027, 3, day, 0, 0, 0, DateTimeKind.Local));

    private static string Standup(params string[] extra) => Event("standup", "Standup",
        ["DTSTART;TZID=America/New_York:20270301T100000", "DTEND;TZID=America/New_York:20270301T103000", "RRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR", .. extra]);

    private static string Override(string title, string was, string start, string end, params string[] extra) => Event("standup", title,
        [$"RECURRENCE-ID;TZID=America/New_York:{was}", $"DTSTART;TZID=America/New_York:{start}", $"DTEND;TZID=America/New_York:{end}", .. extra]);

    [Fact]
    public void Weekly_series_leaves_out_excluded_dates()
    {
        var found = Read(Standup("EXDATE;TZID=America/New_York:20270315T100000"));
        Assert.Equal([Utc(12, 15), Utc(17, 14), Utc(19, 14)], found.Select(e => e.Start));
        Assert.All(found, e => Assert.Equal(TimeSpan.FromMinutes(30), e.End - e.Start));
    }

    [Fact]
    public void Moved_instance_replaces_the_original()
    {
        var found = Read(Standup(), Override("Standup, moved", "20270317T100000", "20270318T130000", "20270318T133000"));
        Assert.Equal([Utc(12, 15), Utc(15, 14), Utc(18, 17), Utc(19, 14)], found.Select(e => e.Start));
        Assert.Equal("Standup, moved", found[2].Title);
    }

    [Fact]
    public void Instance_moved_into_the_window_appears_and_one_moved_out_disappears()
    {
        var found = Read(Standup(),
            Override("Pulled in", "20270324T100000", "20270316T100000", "20270316T103000"),
            Override("Pushed out", "20270315T100000", "20270329T100000", "20270329T103000"));
        Assert.Equal([Utc(12, 15), Utc(16, 14), Utc(17, 14), Utc(19, 14)], found.Select(e => e.Start));
    }

    [Fact]
    public void Cancelled_instance_is_left_out()
    {
        var found = Read(Standup(), Override("Standup", "20270317T100000", "20270317T100000", "20270317T103000", "STATUS:CANCELLED"));
        Assert.Equal([Utc(12, 15), Utc(15, 14), Utc(19, 14)], found.Select(e => e.Start));
    }

    private static string Days(string title, int first, int after) => Event(title, title,
        $"DTSTART;VALUE=DATE:202703{first:00}", $"DTEND;VALUE=DATE:202703{after:00}");

    [Fact]
    public void All_day_and_multi_day_events_run_from_midnight_to_midnight()
    {
        var found = Read(Days("Holiday", 15, 16), Days("Offsite", 9, 13));
        Assert.Equal([("Offsite", Midnight(9), Midnight(13), true), ("Holiday", Midnight(15), Midnight(16), true)],
            found.Select(e => (e.Title, e.Start, e.End, e.AllDay)));
    }

    [Fact]
    public void All_day_events_keep_to_the_window_in_local_days()
    {
        var found = Read(Days("Before", 10, 11), Days("Yesterday", 11, 12), Days("Last", 19, 20), Days("After", 20, 21));
        Assert.Equal(["Yesterday", "Last"], found.Select(e => e.Title));
    }

    [Fact]
    public void All_day_event_without_an_end_lasts_one_day()
    {
        var found = Assert.Single(Read(Event("one", "One", "DTSTART;VALUE=DATE:20270315")));
        Assert.Equal((Midnight(15), Midnight(16)), (found.Start, found.End));
    }

    [Fact]
    public void Another_time_zone_and_utc_name_the_same_instants()
    {
        var found = Read(
            Event("tokyo", "Tokyo", "DTSTART;TZID=Asia/Tokyo:20270316T090000", "DTEND;TZID=Asia/Tokyo:20270316T100000"),
            Event("utc", "Utc", "DTSTART:20270316T050000Z", "DTEND:20270316T060000Z"));
        Assert.Equal([Utc(16, 0), Utc(16, 5)], found.Select(e => e.Start));
        Assert.All(found, e => Assert.False(e.AllDay));
        Assert.All(found, e => Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(e.Start), e.Start.Offset));
    }

    [Fact]
    public void Event_crossing_midnight_stays_whole()
    {
        var found = Assert.Single(Read(Event("night", "Night", "DTSTART;TZID=Europe/London:20270315T233000", "DTEND;TZID=Europe/London:20270316T013000")));
        Assert.Equal((Utc(15, 23, 30), Utc(16, 1, 30)), (found.Start, found.End));
    }

    [Fact]
    public void Event_that_began_before_the_window_and_is_still_running_is_kept()
    {
        static string Z(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
        var found = Read(
            Event("late", "Late", $"DTSTART:{Z(Midnight(11).AddHours(-1))}", $"DTEND:{Z(Midnight(11).AddHours(1))}"),
            Event("done", "Done", $"DTSTART:{Z(Midnight(11).AddHours(-2))}", $"DTEND:{Z(Midnight(11).AddHours(-1))}"));
        Assert.Equal(["Late"], found.Select(e => e.Title));
    }

    [Fact]
    public void Weekly_series_keeps_its_wall_time_across_a_clock_change()
    {
        var found = Read(Event("review", "Review", "DTSTART;TZID=America/New_York:20270305T090000", "DTEND;TZID=America/New_York:20270305T100000", "RRULE:FREQ=WEEKLY;BYDAY=FR"));
        Assert.Equal([Utc(12, 14), Utc(19, 13)], found.Select(e => e.Start));
        Assert.All(found, e => Assert.Equal(TimeSpan.FromHours(1), e.End - e.Start));
    }
}
