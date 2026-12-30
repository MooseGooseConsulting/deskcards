using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeskCards;
using Xunit;

namespace DeskCards.Tests;

public class AddressTests
{
    private const string Secret = "private-0123456789abcdef";
    private static string Address(string name) => $"https://calendar.example.com/ical/{name}/{Secret}/basic.ics";

    private sealed class Server(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(answer(request.RequestUri!.AbsoluteUri));
    }

    private static HttpResponseMessage Answer(string address)
    {
        if (address.Contains("/offline/")) throw new HttpRequestException("No route to " + address);
        if (address.Contains("/slow/")) throw new TaskCanceledException("Timed out on " + address);
        if (address.Contains("/gone/")) return new(HttpStatusCode.NotFound);
        if (address.Contains("/page/")) return new(HttpStatusCode.OK) { Content = new StringContent($"<html>Sign in to see {address}</html>") };
        string day = DateTime.Today.AddDays(1).ToString("yyyyMMdd");
        return new(HttpStatusCode.OK) { Content = new StringContent(EventTests.Ics(EventTests.Event("ok", "Lunch", $"DTSTART;VALUE=DATE:{day}"))) };
    }

    private sealed class Log : TraceListener
    {
        internal readonly StringWriter Text = new();
        public override void Write(string? message) => Text.Write(message);
        public override void WriteLine(string? message) => Text.WriteLine(message);
    }

    private static async Task<(T Result, string Logged)> Logged<T>(Func<Task<T>> run)
    {
        var log = new Log();
        Trace.Listeners.Add(log);
        try { return (await run(), log.Text.ToString()); }
        finally { Trace.Listeners.Remove(log); }
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("slow")]
    [InlineData("gone")]
    [InlineData("page")]
    public async Task One_bad_address_leaves_the_others_showing(string bad)
    {
        using var http = new HttpClient(new Server(Answer));
        var (events, logged) = await Logged(() => CalendarReader.Read(http, [Address(bad), Address("good")], default));
        var found = JsonSerializer.SerializeToElement(Assert.Single(events));
        Assert.Equal("Lunch", found.GetProperty("title").GetString());
        Assert.Equal("#79dcb8", found.GetProperty("color").GetString()); // still the second calendar's colour
        Assert.DoesNotContain(Secret, logged);
    }

    [Fact]
    public async Task When_every_address_fails_the_error_does_not_repeat_them()
    {
        using var http = new HttpClient(new Server(Answer));
        var (error, logged) = await Logged(() => Record.ExceptionAsync(() => CalendarReader.Read(http, [Address("offline"), Address("page")], default)));
        Assert.NotNull(error);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.DoesNotContain(Secret, logged);
    }

    [Fact]
    public async Task Stopping_is_not_reported_as_a_failed_calendar()
    {
        using var http = new HttpClient(new Server(Answer));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CalendarReader.Read(http, [Address("good")], new CancellationToken(true)));
    }

    // The shape and length of a Google secondary calendar's secret address.
    private static string Long(int n) =>
        $"https://calendar.google.com/calendar/ical/{n}{new string('a', 63)}%40group.calendar.google.com/private-{new string('0', 32)}/basic.ics";

    private static string[] Several(int count) => [.. Enumerable.Range(0, count).Select(Long)];

    [Fact]
    public void Too_many_long_addresses_are_explained_without_repeating_them()
    {
        Assert.Null(CalendarAddresses.Problem(string.Join("\r\n", Several(13))));
        string problem = Assert.IsType<string>(CalendarAddresses.Problem(string.Join("\r\n", Several(14))));
        Assert.Contains("2560", problem);
        Assert.DoesNotContain("private-", problem);
    }

    [Fact]
    public void A_line_that_is_not_an_address_is_not_silently_dropped()
    {
        string problem = Assert.IsType<string>(CalendarAddresses.Problem(Address("good") + "\r\nhttp://calendar.example.com/" + Secret));
        Assert.DoesNotContain(Secret, problem);
        Assert.Null(CalendarAddresses.Problem(""));
        Assert.Null(CalendarAddresses.Problem("webcal://calendar.example.com/a.ics\t" + Address("good")));
    }

    [Fact]
    public void Addresses_saved_as_UTF16_are_still_read()
    {
        string text = Long(1) + "\n" + Long(2);
        Assert.Equal(text, CalendarAddresses.Decode(System.Text.Encoding.Unicode.GetBytes(text)));
        Assert.Equal(text, CalendarAddresses.Decode(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Several_long_addresses_survive_Credential_Manager()
    {
        string target = "DeskCards calendar test " + Guid.NewGuid();
        try
        {
            CalendarAddresses.Save(Several(13), target);
            Assert.Equal(Several(13), CalendarAddresses.Load(target));
        }
        finally { CalendarAddresses.Save([], target); }
        Assert.Empty(CalendarAddresses.Load(target));
    }
}
