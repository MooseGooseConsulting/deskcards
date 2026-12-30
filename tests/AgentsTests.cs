using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DeskCards;
using Xunit;

namespace DeskCards.Tests;

/// <summary>A stand-in for agentsview on a free loopback port, answering with invented sessions.</summary>
internal sealed class FakeAgentsView : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly Channel<NetworkStream> streams = Channel.CreateUnbounded<NetworkStream>();
    private readonly ConcurrentBag<TcpClient> clients = [];
    internal volatile object[] Sessions = [];
    internal readonly ConcurrentDictionary<string, object[]> Messages = new();
    internal readonly ConcurrentQueue<string> Asked = new();

    internal FakeAgentsView() { listener.Start(); _ = Accept(); }

    internal string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

    internal static object Session(string id, int minute, string name = "", string first = "", string status = "awaiting_user", bool automated = false) =>
        new { id, agent = "codex", display_name = name, first_message = first, termination_status = status, is_automated = automated, ended_at = $"2026-01-02T03:{minute:00}:00Z" };

    /// <summary>The next event stream a client opens, once it has been told it is ready.</summary>
    internal async Task<NetworkStream> Stream() => await streams.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    internal static void Say(NetworkStream stream, string name) => stream.Write(Encoding.ASCII.GetBytes($"event: {name}\ndata: {{}}\n\n"));

    private async Task Accept()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                clients.Add(client);
                _ = Answer(client);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    private async Task Answer(TcpClient client)
    {
        var stream = client.GetStream();
        var reader = new StreamReader(stream);
        string path = (await reader.ReadLineAsync())?.Split(' ')[1] ?? "";
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
        Asked.Enqueue(path);
        if (path == "/api/v1/events")
        {
            stream.Write("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n"u8);
            Say(stream, "events_ready");
            streams.Writer.TryWrite(stream);
            return;
        }
        object body = path.StartsWith("/api/v1/sessions?", StringComparison.Ordinal)
            ? new { sessions = Sessions }
            : new { messages = Messages.GetValueOrDefault(Uri.UnescapeDataString(path.Split('/')[4]), []) };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(body);
        stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n"));
        stream.Write(json);
        client.Dispose();
    }

    public void Dispose()
    {
        listener.Stop();
        foreach (var client in clients) client.Dispose();
    }
}

public class AgentsTests
{
    private static (Feeds Feeds, ChannelReader<string> Posted) Watch(string url)
    {
        var posted = Channel.CreateUnbounded<string>();
        var feeds = new Feeds(new LayoutSettings { Agents = true, AgentsView = url + "/" }, message => posted.Writer.TryWrite(message));
        // The fallback poll is far off, so only the event stream can cause a second read.
        feeds.WatchAgents(poll: 600, gap: 0, reconnect: 0.1);
        return (feeds, posted.Reader);
    }

    private static async Task<JsonElement> Next(ChannelReader<string> posted, Func<string, bool> wanted)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            string message = await posted.ReadAsync(limit.Token);
            if (wanted(message)) return JsonDocument.Parse(message).RootElement;
        }
    }

    private static object Said(string content) => new { role = "assistant", content };

    [Fact]
    public async Task TheCardListsWhatIsWaitingOnYou()
    {
        using var server = new FakeAgentsView();
        server.Sessions =
        [
            FakeAgentsView.Session("plain", 30, first: "Paint the **shed**"),
            FakeAgentsView.Session("codex:asking", 10, name: "Sort the seed box"),
            FakeAgentsView.Session("robot", 40, automated: true),
            FakeAgentsView.Session("finished", 50, status: "clean"),
        ];
        server.Messages["codex:asking"] = [Said("Shall I label the jars?")];
        // The newest message is only a tool call, so the question under it is stale.
        server.Messages["plain"] = [Said("[Bash: check]\n$ ls"), Said("Do you want a second coat?")];
        var (feeds, posted) = Watch(server.Url);
        using var _ = feeds;

        var rows = (await Next(posted, m => m.Contains("seed box"))).GetProperty("data").EnumerateArray().ToArray();

        Assert.Equal(["Sort the seed box", "Paint the shed"], rows.Select(r => r.GetProperty("name").GetString()));
        Assert.Equal([true, false], rows.Select(r => r.GetProperty("asked").GetBoolean()));
        Assert.Equal(["Shall I label the jars?", "Do you want a second coat?"], rows.Select(r => r.GetProperty("ask").GetString()));
        Assert.Equal("Codex", rows[0].GetProperty("from").GetString());
        Assert.Equal($"{server.Url}/sessions/codex/asking", rows[0].GetProperty("url").GetString());
        Assert.Equal("codex:asking 2026-01-02T03:10:00Z", rows[0].GetProperty("id").GetString());
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:10:00Z").ToUnixTimeMilliseconds(), rows[0].GetProperty("since").GetInt64());
        Assert.Contains(server.Asked, p => p.StartsWith("/api/v1/sessions?active_since=", StringComparison.Ordinal) && p.EndsWith("Z&limit=100", StringComparison.Ordinal));
        Assert.Contains("/api/v1/sessions/codex%3Aasking/messages?direction=desc&limit=3&roles=assistant", server.Asked);
    }

    [Fact]
    public async Task NoMoreThanTwelveAreListed()
    {
        using var server = new FakeAgentsView();
        server.Sessions = [.. Enumerable.Range(1, 15).Select(i => FakeAgentsView.Session($"s{i}", i, name: $"Task {i}"))];
        var (feeds, posted) = Watch(server.Url);
        using var _ = feeds;

        var rows = (await Next(posted, m => m.Contains("Task"))).GetProperty("data").EnumerateArray().ToArray();

        Assert.Equal(12, rows.Length);
        Assert.Equal("Task 15", rows[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task AServerThatIsDownIsNoAnswer()
    {
        string url;
        using (var server = new FakeAgentsView()) url = server.Url;
        var (feeds, posted) = Watch(url);
        using var _ = feeds;

        var message = await Next(posted, _ => true);

        Assert.Equal("agents", message.GetProperty("k").GetString());
        Assert.Equal("No answer yet", message.GetProperty("error").GetString());
    }

    [Fact]
    public async Task EventsBringANewReadAndADroppedStreamIsOpenedAgain()
    {
        using var server = new FakeAgentsView();
        server.Sessions = [FakeAgentsView.Session("one", 1, name: "First task")];
        var (feeds, posted) = Watch(server.Url);
        using var _ = feeds;
        var stream = await server.Stream();
        // One read at the start and one for "ready". Both are taken, so only the event can cause the next.
        await Next(posted, m => m.Contains("First task"));
        await Next(posted, m => m.Contains("First task"));

        server.Sessions = [FakeAgentsView.Session("two", 2, name: "Second task")];
        FakeAgentsView.Say(stream, "data_changed");
        await Next(posted, m => m.Contains("Second task"));

        server.Sessions = [FakeAgentsView.Session("three", 3, name: "Third task")];
        stream.Close();
        await server.Stream();
        await Next(posted, m => m.Contains("Third task"));
    }
}

public class SessionPageTests
{
    [Theory]
    [InlineData("abc-123", "http://example.test/sessions/abc-123")]
    [InlineData("codex:abc-123", "http://example.test/sessions/codex/abc-123")]
    [InlineData("tool:a:b c", "http://example.test/sessions/tool/a:b%20c")]
    public void TheAgentPrefixIsItsOwnPartOfTheAddress(string id, string page) =>
        Assert.Equal(page, Feeds.SessionPage("http://example.test", id));
}
