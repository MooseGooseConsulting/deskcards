using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCards;

/// <summary>
/// Reads the live data and hands it to the page as small JSON messages. Addresses, host names and account
/// names come from layout.json, never from the source, apart from agentsview's usual address on this PC.
/// A feed that isn't set up stays silent.
/// </summary>
internal sealed partial class Feeds(LayoutSettings layout, Action<string> post) : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, string> latest = new();
    private readonly SemaphoreSlim calendarNow = new(0, 1);
    private Process? driveReader;
    private bool started;

    /// <summary>False while the desktop is covered, when nobody can see the GPU trace.</summary>
    internal volatile bool Watching = true;

    internal void Start()
    {
        if (started) return;
        started = true;
        string? station = layout.Station?.TrimEnd('/');
        if (station is not null)
        {
            Every("todos", 60, async () => await Json($"{station}/api/feeds/todos"));
            if (layout.RackFeed is { } rack) Every("rack", 30, async () => Rack(await Json($"{station}/api/feeds/{rack}")));
        }
        if (layout.Agents) WatchAgents();
        if (layout.PullRequestOwners is { Length: > 0 }) Every("prs", 180, PullRequests);
        if (layout.DriveHost is not null) _ = Drives();
        _ = Gpu();
        _ = Calendar();
    }

    /// <summary>Sends everything known so far, for a page that has just loaded.</summary>
    internal void Replay() { foreach (string message in latest.Values) post(message); }

    internal void RefreshCalendar() { try { calendarNow.Release(); } catch (SemaphoreFullException) { } }

    private void Send(string name, object data)
    {
        string message = JsonSerializer.Serialize(new { t = "feed", k = name, at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), data });
        if (name is not ("gpu" or "io")) latest[name] = message;
        post(message);
    }

    private void Fail(string name, string error) => post(JsonSerializer.Serialize(new { t = "feed", k = name, error }));

    private void Every(string name, int seconds, Func<Task<object>> read) => _ = Task.Run(async () =>
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            try { Send(name, await read()); }
            catch (Exception e) when (!stop.IsCancellationRequested) { failures++; Trace.WriteLine($"{name}: {e.GetType().Name}: {e.Message}"); Fail(name, "No answer yet"); }
            catch (OperationCanceledException) { return; }
            if (!await Wait(RetryAfter(latest.ContainsKey(name), failures, seconds))) return;
        }
    });

    /// <summary>A feed that has never been read gets three quick retries before settling to its interval.</summary>
    internal static int RetryAfter(bool everRead, int failures, int interval) => !everRead && failures <= 3 ? Math.Min(10, interval) : interval;

    private async Task<bool> Wait(double seconds)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), stop.Token); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private async Task<JsonElement> Json(string url)
    {
        using var document = JsonDocument.Parse(await Http.GetStringAsync(url, stop.Token));
        return document.RootElement.Clone();
    }

    private static ProcessStartInfo Quiet(string file, IEnumerable<string> arguments) => new(file, arguments)
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
    };

    private static void Kill(Process process)
    {
        try { process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
    }

    // ---- agents stopped on your turn, from the local agentsview server

    private readonly Dictionary<string, (string Ended, string Ask, bool Asked)> asks = [];
    private readonly SemaphoreSlim agentsNow = new(0, 1);
    private string AgentsView => (layout.AgentsView ?? "http://127.0.0.1:8080").TrimEnd('/');

    /// <summary>Reads when agentsview says something changed, and every <paramref name="poll"/> seconds in case it doesn't.</summary>
    internal void WatchAgents(int poll = 120, double gap = 30, double reconnect = 10)
    {
        _ = Task.Run(() => ReadAgents(poll, gap));
        _ = Task.Run(() => ListenForChanges(reconnect));
    }

    // The page greys the card when it is 5 minutes old, and sessions leave the 12 hours without any event.
    private async Task ReadAgents(int poll, double gap)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            try { Send("agents", await Agents()); }
            catch (Exception e) when (!stop.IsCancellationRequested) { failures++; Trace.WriteLine($"agents: {e.GetType().Name}: {e.Message}"); Fail("agents", "No answer yet"); }
            catch (OperationCanceledException) { return; }
            int pause = RetryAfter(latest.ContainsKey("agents"), failures, poll);
            // Busy agents report changes every few seconds, so a change is held until the gap is over.
            double held = Math.Min(gap, pause);
            if (!await Wait(held)) return;
            try { await agentsNow.WaitAsync(TimeSpan.FromSeconds(pause - held), stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ListenForChanges(double reconnect)
    {
        do
        {
            try
            {
                using var response = await Http.GetAsync($"{AgentsView}/api/v1/events", HttpCompletionOption.ResponseHeadersRead, stop.Token);
                response.EnsureSuccessStatusCode();
                using var stream = new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token));
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                while (true)
                {
                    quiet.CancelAfter(TimeSpan.FromSeconds(90)); // a heartbeat is due every 30
                    if (await stream.ReadLineAsync(quiet.Token) is not { } line) break;
                    // "Ready" covers whatever changed while there was no stream.
                    if (line is "event: events_ready" or "event: data_changed")
                        try { agentsNow.Release(); } catch (SemaphoreFullException) { }
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested) { Trace.WriteLine($"agents events: {e.GetType().Name}: {e.Message}"); }
            catch (OperationCanceledException) { return; }
        }
        while (await Wait(reconnect));
    }

    private async Task<object> Agents()
    {
        string since = DateTime.UtcNow.AddHours(-12).ToString("s") + "Z";
        var list = await Json($"{AgentsView}/api/v1/sessions?active_since={since}&limit=100");
        var waiting = new List<(DateTimeOffset At, bool Asked, object Row)>();
        foreach (var s in list.GetProperty("sessions").EnumerateArray()
            .Where(s => Text(s, "termination_status") == "awaiting_user" && !Flag(s, "is_automated"))
            .OrderByDescending(s => Text(s, "ended_at"), StringComparer.Ordinal).Take(12))
        {
            string id = Text(s, "id"), ended = Text(s, "ended_at");
            if (!asks.TryGetValue(id, out var ask) || ask.Ended != ended)
            {
                var said = await Json($"{AgentsView}/api/v1/sessions/{Uri.EscapeDataString(id)}/messages?direction=desc&limit=3&roles=assistant");
                // A message can be nothing but thinking or a tool call. An older one gives the line, but its question is stale.
                var (line, asked, age) = said.GetProperty("messages").EnumerateArray()
                    .Select(m => Text(m, "content")).Where(c => c.Length > 0)
                    .Select((c, i) => { var (l, a) = LastWord(c); return (Line: l, Asked: a, Age: i); })
                    .FirstOrDefault(w => w.Line.Length > 0);
                asks[id] = ask = (ended, line ?? "", asked && age == 0);
            }
            string agent = Text(s, "agent"), name = Text(s, "display_name");
            if (name.Length == 0) name = OneLine(Text(s, "first_message"));
            var at = DateTimeOffset.Parse(ended, null);
            waiting.Add((at, ask.Asked, new
            {
                id = $"{id} {ended}", name = Short(name, 70), from = agent.Length == 0 ? "" : char.ToUpperInvariant(agent[0]) + agent[1..],
                ask = ask.Ask, asked = ask.Asked, since = at.ToUnixTimeMilliseconds(), url = SessionPage(AgentsView, id),
            }));
        }
        return waiting.OrderByDescending(w => w.Asked).ThenByDescending(w => w.At).Select(w => w.Row).ToArray();
    }

    /// <summary>The session's page. An agent prefix, as in "codex:123", is a path segment of its own there.</summary>
    internal static string SessionPage(string server, string id) =>
        $"{server}/sessions/{string.Join('/', id.Split(':', 2).Select(part => Uri.EscapeDataString(part).Replace("%3A", ":")))}";

    /// <summary>
    /// The question a message ends on, or its closing line when it doesn't ask anything. Only a question put to
    /// the reader counts: not one that is quoted, described or answered. A missed question beats a false one.
    /// </summary>
    internal static (string Line, bool Asked) LastWord(string message)
    {
        string text = CodeBlock().Replace(HiddenBlock().Replace(ToolCall().Replace(Thinking().Replace(message.Replace("\r", ""), ""), ""), ""), "");
        var lines = text.Split('\n').Where(l => !l.TrimStart().StartsWith('>'))
            .Select(l => (Text: OneLine(CodeSpan().Replace(l, m => m.Value.Replace('?', Hidden))), Item: ListItem().IsMatch(l)))
            .Where(l => l.Text.Length > 0).ToArray();
        if (lines.Length == 0) return ("", false);
        // The last line, and when that is a list of options or an aside, back to the line that introduces it.
        for (int i = lines.Length - 1; i >= Math.Max(0, lines.Length - 6); i--)
        {
            if (Question(lines[i].Text) is { } question) return (Short(question.Replace(Hidden, '?'), 170), true);
            if (!lines[i].Item && !Aside().IsMatch(lines[i].Text)) break;
        }
        return (Short(lines[^1].Text.Replace(Hidden, '?'), 170), false);
    }

    private const char Hidden = '\u0001';

    private static string? Question(string line)
    {
        // Same length as the line, so positions found here hold in the line itself.
        string bare = Quoted().Replace(line, m => new string('_', m.Length));
        int end = bare.Length;
        foreach (int start in SentenceBreak().Matches(bare).Select(m => m.Index + m.Length).Reverse().Append(0))
        {
            string sentence = bare[start..end].TrimEnd(' ', ')', '*', '_');
            if (sentence.EndsWith('?') && !Answered().IsMatch(bare[end..]) && (DirectAsk().IsMatch(sentence) || ShortAsk().IsMatch(sentence)
                || (OpenAsk().IsMatch(sentence) && Personal().IsMatch(sentence))))
                return line[start..(start + sentence.Length)].TrimStart('(', ' ');
            end = start;
        }
        return null;
    }

    // What may come before the asking words: "So, ...", "One question: ...", "After that, ...".
    private const string Lead = @"^\(?(?:(?:and|so|also|or|but|then|now|ok|okay)[, ]+)?(?:(?:one |last |quick |my )?question(?: for you)?: |[^,:?]{0,90}, (?:and |or |so |then )?)?";

    [GeneratedRegex(Lead + @"(?:do you|would you|should (?:i|we)|shall (?:i|we)|(?:can|may|could) i|(?:can|could|will) you|are you|did you|have you|want me|you want|do (?:i|we)|(?:is it )?ok(?:ay)? (?:if|to)|would it help|any objection)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DirectAsk();
    [GeneratedRegex(Lead + @"(?:which|what|how|where|when|who|is that|is this|is it|does that|does this|are those|are these|any)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpenAsk();
    [GeneratedRegex(@"^(?:sounds? good|proceed|go ahead|ready|ok|okay|thoughts|which (?:one|option))\?$", RegexOptions.IgnoreCase)] private static partial Regex ShortAsk();
    [GeneratedRegex(@"\b(?:you|your|I|me|my|we|us|our)\b", RegexOptions.IgnoreCase)] private static partial Regex Personal();
    [GeneratedRegex(@"^[\s)*_]*(?:because|yes|no|not |the answer)\b", RegexOptions.IgnoreCase)] private static partial Regex Answered();
    [GeneratedRegex(@"(?<=[.!?][)*_]{0,3})\s+")] private static partial Regex SentenceBreak();
    // An opening quote that never closes hides the rest of the line.
    [GeneratedRegex(@"""[^""]*(?:""|$)|“[^”]*(?:”|$)|‘[^’]*(?:’|$)")] private static partial Regex Quoted();
    [GeneratedRegex(@"`[^`]*`")] private static partial Regex CodeSpan();
    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])\s")] private static partial Regex ListItem();
    [GeneratedRegex(@"^(?:\(|if (?:not|so|yes)\b|otherwise\b|either way\b)", RegexOptions.IgnoreCase)] private static partial Regex Aside();
    [GeneratedRegex(@"\[Thinking\].*?(?:\[/Thinking\]|$)", RegexOptions.Singleline)] private static partial Regex Thinking();
    // agentsview writes a tool call into the message as a tagged line followed by its input.
    [GeneratedRegex(@"^\[(?:Bash|Read|Write|Edit|Grep|Glob|Task|Agent|Skill|Tool)\b[^\n]*\]$.*", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ToolCall();

    // Bookkeeping some agents append, such as <memory-citation>...</memory-citation>. The app never shows it.
    [GeneratedRegex(@"<([a-z]+(?:[-_][a-z]+)+)\b[^>]*>.*?(?:</\1>|$)", RegexOptions.Singleline)] private static partial Regex HiddenBlock();

    private static string OneLine(string s) => Spaces().Replace(Markup().Replace(s, "$1"), " ").Trim(' ', '-', '*', '#', '>', '`');
    private static string Short(string s, int most) => s.Length <= most ? s : s[..(most - 1)].TrimEnd() + "…";
    [GeneratedRegex("```.*?(```|$)", RegexOptions.Singleline)] private static partial Regex CodeBlock();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)|\*\*|__|`")] private static partial Regex Markup();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    // ---- open pull requests, leaving out the dependency bots

    internal HttpClient GitHub = Http;
    internal Func<string?> Token = GitHubToken.Load;
    private readonly HashSet<string> rejected = [];
    private DateTimeOffset quietUntil;
    private (string Token, int Total, JsonElement Nodes)? lastRead;

    internal async Task<object> PullRequests()
    {
        string? token = Token();
        if (token is null) return NoPullRequests("No GitHub token");
        if (rejected.Contains(token)) return NoPullRequests("GitHub rejected the token");
        if (DateTimeOffset.UtcNow < quietUntil) return Limited(token);
        // Two small queries: asking for checks and mergeability on every one is far slower than on the 4 shown.
        string search = "is:pr is:open archived:false sort:updated-desc -head:renovate -head:dependabot " + string.Join(' ', layout.PullRequestOwners!.Select(o => "user:" + o));
        const string find = "query($q:String!){search(type:ISSUE,first:4,query:$q){issueCount nodes{... on PullRequest{id}}}}";
        const string read = "query($ids:[ID!]!){nodes(ids:$ids){... on PullRequest{number title url updatedAt isDraft " +
            "mergeable reviewDecision repository{name} commits(last:1){nodes{commit{statusCheckRollup{state}}}}}}}";
        try
        {
            var result = (await Query(token, find, new { q = search })).GetProperty("search");
            var newest = result.GetProperty("nodes").EnumerateArray().Select(p => Text(p, "id")).ToArray();
            var nodes = newest.Length == 0 ? result.GetProperty("nodes") : (await Query(token, read, new { ids = newest })).GetProperty("nodes");
            int total = result.GetProperty("issueCount").GetInt32();
            var card = PullRequestCard(total, nodes);
            lastRead = (token, total, nodes);
            return card;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            rejected.Add(token);
            return NoPullRequests("GitHub rejected the token");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests) { return Limited(token); }
    }

    private static object NoPullRequests(string note) => new { total = 0, list = Array.Empty<object>(), note };

    private object Limited(string token)
    {
        string note = $"GitHub limit until {quietUntil.ToLocalTime():t}";
        // Only for the token that read it: another may belong to another account.
        return lastRead is { } last && last.Token == token ? PullRequestCard(last.Total, last.Nodes, note) : NoPullRequests(note);
    }

    /// <summary>
    /// One GraphQL query, returning its data. A rate limit sets <see cref="quietUntil"/> and is thrown as 429,
    /// however GitHub reported it. The token goes to api.github.com only and is never part of an error.
    /// </summary>
    private async Task<JsonElement> Query(string token, string query, object variables)
    {
        // The first query can use up the limit, leaving none for the second.
        if (DateTimeOffset.UtcNow < quietUntil) throw new HttpRequestException("GitHub rate limit", null, HttpStatusCode.TooManyRequests);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql") { Content = JsonContent.Create(new { query, variables }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("DeskCards");
        using var response = await GitHub.SendAsync(request, stop.Token);
        string body = await response.Content.ReadAsStringAsync(stop.Token);

        bool spent = Header(response, "x-ratelimit-remaining") == "0";
        DateTimeOffset? reset = spent && long.TryParse(Header(response, "x-ratelimit-reset"), out long at) ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
        var retry = response.Headers.RetryAfter;
        DateTimeOffset? asked = retry?.Date ?? (retry?.Delta is { } delta ? DateTimeOffset.UtcNow + delta : null);
        if (spent) quietUntil = reset ?? DateTimeOffset.UtcNow.AddMinutes(1);

        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable && asked is not null
            || response.StatusCode == HttpStatusCode.Forbidden && (spent || asked is not null || body.Contains("rate limit", StringComparison.OrdinalIgnoreCase));
        if (!limited && response.IsSuccessStatusCode)
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("errors", out var errors)) return document.RootElement.GetProperty("data").Clone();
            limited = errors.EnumerateArray().Any(e => Text(e, "type") is "RATE_LIMITED" or "RATE_LIMIT");
            if (!limited) throw new HttpRequestException("GraphQL: " + Text(errors[0], "message"));
        }
        if (!limited) throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}", null, response.StatusCode);
        // With no time given, GitHub asks for at least a minute.
        // A used-up limit's reset may be later than Retry-After, so the later of the two holds.
        var until = asked ?? reset ?? DateTimeOffset.UtcNow.AddMinutes(1);
        if (until > quietUntil) quietUntil = until;
        throw new HttpRequestException("GitHub rate limit", null, HttpStatusCode.TooManyRequests);
    }

    private static string? Header(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    /// <summary>The card's data. It is read in full here, because it is sent after the JSON document is gone.</summary>
    internal static object PullRequestCard(int total, JsonElement nodes, string? note = null) => new
    {
        total,
        note,
        list = nodes.EnumerateArray().Select(p => new
        {
            repo = Text(p.GetProperty("repository"), "name"), n = p.GetProperty("number").GetInt32(), title = Text(p, "title"),
            url = Text(p, "url"), updated = Text(p, "updatedAt"), state = PullRequestState(p),
        }).ToArray(),
    };

    internal static string PullRequestState(JsonElement p)
    {
        var rollup = p.GetProperty("commits").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("commit").GetProperty("statusCheckRollup"))
            .FirstOrDefault(r => r.ValueKind == JsonValueKind.Object);
        string checks = rollup.ValueKind == JsonValueKind.Object ? Text(rollup, "state") : "", review = Text(p, "reviewDecision");
        return Text(p, "mergeable") == "CONFLICTING" ? "Conflicts" : checks is "FAILURE" or "ERROR" ? "Checks failed"
            : review == "CHANGES_REQUESTED" ? "Changes asked" : checks is "PENDING" or "EXPECTED" ? "Checks running"
            : Flag(p, "isDraft") ? "Draft" : review == "REVIEW_REQUIRED" ? "Needs review" : checks == "SUCCESS" ? "Ready to merge" : "No checks";
    }

    // ---- GPUs in the other machine

    private object Rack(JsonElement d) => new
    {
        name = layout.RackName ?? "Rack",
        up = d.GetProperty("host").TryGetProperty("up", out var up) && up.ValueKind == JsonValueKind.True,
        gpus = d.GetProperty("gpus").EnumerateArray().Select(g => new
        {
            load = Number(g, "util"), power = Number(g, "powerWatts"), temp = Number(g, "tempC"),
            used = Number(g, "memUsedBytes") / 1073741824, memory = Number(g, "memTotalBytes") / 1073741824,
        }),
    };

    private async Task Gpu()
    {
        using var gpu = new GpuReader();
        while (gpu.Works && await Wait(0.2))
            if (Watching && gpu.Read() is { } reading) Send("gpu", reading);
    }

    // ---- drives: one long ssh connection running drives.py, which prints a line whenever something is new

    private async Task Drives()
    {
        string script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "drives.py"));
        int failures = 0;
        do
        {
            try
            {
                var start = Quiet("ssh", ["-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15", layout.DriveHost!, "python3 -u -"]);
                start.RedirectStandardInput = true;
                using var process = driveReader = Process.Start(start)!;
                process.ErrorDataReceived += (_, _) => { };
                process.BeginErrorReadLine();
                await process.StandardInput.WriteAsync(script);
                process.StandardInput.Close();
                while (await process.StandardOutput.ReadLineAsync(stop.Token) is { } line)
                {
                    using var document = JsonDocument.Parse(line);
                    foreach (var feed in document.RootElement.EnumerateObject()) Send(feed.Name, feed.Value.Clone());
                }
            }
            catch (Exception e) when (e is Win32Exception or IOException or JsonException or InvalidOperationException) { Trace.WriteLine("drives: " + e.Message); }
            catch (OperationCanceledException) { return; }
            finally { if (driveReader is { } reader) { Kill(reader); driveReader = null; } }
            failures++;
            Fail("drives", "No answer yet");
        }
        while (await Wait(RetryAfter(latest.ContainsKey("drives"), failures, 60)));
    }

    // ---- calendar

    private async Task Calendar()
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            string[] addresses = CalendarAddresses.Load();
            if (addresses.Length > 0)
                try { Send("calendar", new { events = await CalendarReader.Read(Http, addresses, stop.Token) }); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception e) { failures++; Trace.WriteLine("calendar: " + e.GetType().Name); Fail("calendar", "No answer yet"); }
            else if (latest.ContainsKey("calendar")) Send("calendar", new { connected = false, events = Array.Empty<object>() });
            int pause = addresses.Length > 0 ? RetryAfter(latest.ContainsKey("calendar"), failures, 600) : 600;
            try { await calendarNow.WaitAsync(TimeSpan.FromSeconds(pause), stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static double Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public void Dispose()
    {
        stop.Cancel();
        if (driveReader is { } reader) Kill(reader);
    }
}
