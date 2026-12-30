using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCards;

/// <summary>
/// Reads the live data and hands it to the page as small JSON messages. Addresses, host names and account
/// names come from layout.json, never from the source. A feed that isn't set up stays silent.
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
        if (layout.Agents) Every("agents", 30, Agents);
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
        while (!stop.IsCancellationRequested)
        {
            try { Send(name, await read()); }
            catch (Exception e) when (!stop.IsCancellationRequested) { Trace.WriteLine($"{name}: {e.Message}"); Fail(name, "No answer yet"); }
            catch (OperationCanceledException) { return; }
            if (!await Wait(seconds)) return;
        }
    });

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

    private async Task<string> Run(string file, params string[] arguments)
    {
        using var process = new Process { StartInfo = Quiet(file, arguments) };
        process.Start();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            string output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode != 0) throw new IOException($"{file} exited {process.ExitCode}: {await errors}");
            return output;
        }
        catch (OperationCanceledException) { Kill(process); throw; }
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

    // ---- agents stopped on your turn, from the local agentsview archive

    private readonly Dictionary<string, (string Ended, string Ask, bool Asked)> asks = [];

    private async Task<object> Agents()
    {
        string tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "agentsview.exe");
        if (!File.Exists(tool)) tool = "agentsview";
        string text = await Run(tool, "session", "list", "--since", "12h", "--limit", "100", "--json");
        using var document = JsonDocument.Parse(text[text.IndexOf('{')..]);
        var waiting = new List<(DateTimeOffset At, bool Asked, object Row)>();
        foreach (var s in document.RootElement.GetProperty("sessions").EnumerateArray()
            .Where(s => Text(s, "termination_status") == "awaiting_user" && !Flag(s, "is_automated"))
            .OrderByDescending(s => Text(s, "ended_at"), StringComparer.Ordinal).Take(12))
        {
            string id = Text(s, "id"), ended = Text(s, "ended_at");
            if (!asks.TryGetValue(id, out var ask) || ask.Ended != ended)
            {
                string said = await Run(tool, "session", "messages", id, "--direction", "desc", "--limit", "3", "--role", "assistant", "--json");
                using var messages = JsonDocument.Parse(said[said.IndexOf('{')..]);
                string final = messages.RootElement.GetProperty("messages").EnumerateArray()
                    .Select(m => Text(m, "content")).FirstOrDefault(c => c.Length > 0) ?? "";
                var (line, asked) = LastWord(final);
                asks[id] = ask = (ended, line, asked);
            }
            string agent = Text(s, "agent"), name = Text(s, "display_name");
            if (name.Length == 0) name = OneLine(Text(s, "first_message"));
            var at = DateTimeOffset.Parse(ended, null);
            waiting.Add((at, ask.Asked, new
            {
                id = $"{id} {ended}", name = Short(name, 70), from = agent.Length == 0 ? "" : char.ToUpperInvariant(agent[0]) + agent[1..],
                ask = ask.Ask, asked = ask.Asked, since = at.ToUnixTimeMilliseconds(), url = Text(s, "web_url"),
            }));
        }
        return waiting.OrderByDescending(w => w.Asked).ThenByDescending(w => w.At).Select(w => w.Row).ToArray();
    }

    /// <summary>The question a message ends on, or its closing line when it doesn't ask anything.</summary>
    internal static (string Line, bool Asked) LastWord(string message)
    {
        string[] lines = [.. CodeBlock().Replace(message, "").Split('\n').Select(OneLine).Where(l => l.Length > 0)];
        if (lines.Length == 0) return ("", false);
        foreach (string line in lines.TakeLast(4).Reverse())
        {
            int mark = line.LastIndexOf('?');
            if (mark < 0) continue;
            int start = line.LastIndexOfAny(['.', '!', '?'], Math.Max(0, mark - 1));
            while (start > 0 && start + 1 < line.Length && line[start + 1] != ' ') start = line.LastIndexOfAny(['.', '!', '?'], start - 1);
            return (Short(line[(start + 1)..(mark + 1)].Trim(), 170), true);
        }
        return (Short(lines[^1], 170), false);
    }

    private static string OneLine(string s) => Spaces().Replace(Markup().Replace(s, "$1"), " ").Trim(' ', '-', '*', '#', '>', '`');
    private static string Short(string s, int most) => s.Length <= most ? s : s[..(most - 1)].TrimEnd() + "…";
    [GeneratedRegex("```.*?(```|$)", RegexOptions.Singleline)] private static partial Regex CodeBlock();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)|\*\*|__|`")] private static partial Regex Markup();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    // ---- open pull requests, leaving out the dependency bots

    private async Task<object> PullRequests()
    {
        string search = "is:pr is:open archived:false sort:updated-desc " + string.Join(' ', layout.PullRequestOwners!.Select(o => "user:" + o));
        const string query = "query($q:String!){search(type:ISSUE,first:60,query:$q){nodes{... on PullRequest{number title url updatedAt isDraft " +
            "mergeable reviewDecision headRefName author{login} repository{name} commits(last:1){nodes{commit{statusCheckRollup{state}}}}}}}}";
        using var document = JsonDocument.Parse(await Run("gh", "api", "graphql", "-f", "query=" + query, "-f", "q=" + search));
        var mine = document.RootElement.GetProperty("data").GetProperty("search").GetProperty("nodes").EnumerateArray()
            .Where(p => !Regex.IsMatch(Text(p, "headRefName"), "^(renovate|dependabot)/")).ToArray();
        return new
        {
            total = mine.Length,
            list = mine.Take(4).Select(p => new
            {
                repo = Text(p.GetProperty("repository"), "name"), n = p.GetProperty("number").GetInt32(), title = Text(p, "title"),
                url = Text(p, "url"), updated = Text(p, "updatedAt"), state = PullRequestState(p),
            }),
        };
    }

    private static string PullRequestState(JsonElement p)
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
            Fail("drives", "No answer yet");
        }
        while (await Wait(60));
    }

    // ---- calendar

    private async Task Calendar()
    {
        while (!stop.IsCancellationRequested)
        {
            string[] addresses = CalendarAddresses.Load();
            if (addresses.Length > 0)
                try { Send("calendar", new { events = await CalendarReader.Read(Http, addresses, stop.Token) }); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception e) { Trace.WriteLine("calendar: " + e.GetType().Name); Fail("calendar", "No answer yet"); }
            try { await calendarNow.WaitAsync(TimeSpan.FromMinutes(10), stop.Token); } catch (OperationCanceledException) { return; }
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
