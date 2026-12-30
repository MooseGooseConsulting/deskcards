using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeskCards;
using Xunit;

namespace DeskCards.Tests;

public class GitHubTests
{
    private const string Invented = "invented-token-0123456789";

    private const string Found = """{"data":{"search":{"issueCount":9,"nodes":[{"id":"PR_sample"}]}}}""";
    private const string Shown = """
        {"data":{"nodes":[{"number":7,"title":"Sample change","url":"https://example.test/7","updatedAt":"2026-01-02T03:04:05Z",
        "isDraft":false,"mergeable":"MERGEABLE","reviewDecision":"APPROVED","repository":{"name":"sample"},
        "commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"SUCCESS"}}}]}}]}}
        """;

    private sealed class GitHubFake(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        internal readonly List<(Uri Url, string? Authorization, string Body)> Asked = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Asked.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), await request.Content!.ReadAsStringAsync(stop)));
            return answers[Asked.Count - 1]();
        }
    }

    private static Func<HttpResponseMessage> Answer(string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers) => () =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        foreach (var (name, value) in headers) response.Headers.Add(name, value);
        return response;
    };

    private static Feeds Watching(GitHubFake github, Func<string?>? token = null) =>
        new(new LayoutSettings { PullRequestOwners = ["sample-owner"] }, _ => { }) { GitHub = new HttpClient(github), Token = token ?? (() => Invented) };

    private static async Task<JsonElement> Card(Feeds feeds) => JsonSerializer.SerializeToElement(await feeds.PullRequests());

    private static string? Note(JsonElement card) => card.GetProperty("note").GetString();

    [Fact]
    public async Task A_good_answer_fills_the_card()
    {
        var github = new GitHubFake(Answer(Found), Answer(Shown));
        using var feeds = Watching(github);
        var card = await Card(feeds);

        Assert.Equal(9, card.GetProperty("total").GetInt32());
        Assert.Equal("Ready to merge", card.GetProperty("list")[0].GetProperty("state").GetString());
        Assert.Null(Note(card));
        Assert.All(github.Asked, a => Assert.Equal(("https://api.github.com/graphql", "Bearer " + Invented), (a.Url.AbsoluteUri, a.Authorization)));
        Assert.Contains("user:sample-owner", github.Asked[0].Body);
        Assert.Contains("\"ids\":[\"PR_sample\"]", github.Asked[1].Body);
        Assert.DoesNotContain(Invented, card.GetRawText() + github.Asked[0].Body + github.Asked[1].Body);
    }

    [Fact]
    public async Task With_no_token_nothing_is_asked_until_one_appears()
    {
        var github = new GitHubFake(Answer(Found), Answer(Shown));
        string? token = null;
        using var feeds = Watching(github, () => token);

        Assert.Equal("No GitHub token", Note(await Card(feeds)));
        Assert.Empty(github.Asked);

        token = Invented;
        Assert.Null(Note(await Card(feeds)));
        Assert.Equal(2, github.Asked.Count);
    }

    [Fact]
    public async Task A_rejected_token_is_not_sent_again()
    {
        var github = new GitHubFake(Answer("""{"message":"Bad credentials"}""", HttpStatusCode.Unauthorized), Answer(Found), Answer(Shown));
        string token = Invented;
        using var feeds = Watching(github, () => token);

        Assert.Equal("GitHub rejected the token", Note(await Card(feeds)));
        Assert.Equal("GitHub rejected the token", Note(await Card(feeds)));
        Assert.Single(github.Asked);

        token = "invented-replacement";
        Assert.Null(Note(await Card(feeds)));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "retry-after", "600")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "retry-after", "600")]
    [InlineData(HttpStatusCode.Forbidden, "retry-after", "600")]
    [InlineData(HttpStatusCode.Forbidden, "x-ratelimit-remaining", "0")]
    [InlineData(HttpStatusCode.Forbidden, "x-other", "secondary limit, no time given")]
    [InlineData(HttpStatusCode.OK, "x-other", "GraphQL reports its limit with a 200")]
    public async Task A_rate_limit_stops_the_asking(HttpStatusCode status, string header, string value)
    {
        string body = status == HttpStatusCode.OK ? """{"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}"""
            : header == "x-other" ? """{"message":"You have exceeded a rate limit"}""" : "{}";
        var github = new GitHubFake(Answer(body, status, (header, value)));
        using var feeds = Watching(github);

        Assert.StartsWith("GitHub limit until", Note(await Card(feeds)));
        Assert.StartsWith("GitHub limit until", Note(await Card(feeds)));
        Assert.Single(github.Asked);
    }

    [Fact]
    public async Task The_last_reading_stays_on_the_card_once_the_limit_is_used_up()
    {
        string reset = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString();
        var github = new GitHubFake(Answer(Found), Answer(Shown, HttpStatusCode.OK, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset)));
        using var feeds = Watching(github);
        await Card(feeds);
        var card = await Card(feeds);

        Assert.StartsWith("GitHub limit until", Note(card));
        Assert.Equal(1, card.GetProperty("list").GetArrayLength());
        Assert.Equal(2, github.Asked.Count);
    }

    [Fact]
    public async Task A_search_that_uses_up_the_limit_is_not_followed_by_the_second_query()
    {
        string reset = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString();
        var github = new GitHubFake(Answer(Found, HttpStatusCode.OK, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset)));
        using var feeds = Watching(github);

        Assert.StartsWith("GitHub limit until", Note(await Card(feeds)));
        Assert.Single(github.Asked);
    }

    [Fact]
    public async Task A_used_up_limit_with_no_reset_time_still_waits()
    {
        var github = new GitHubFake(Answer(Found, HttpStatusCode.OK, ("x-ratelimit-remaining", "0")));
        using var feeds = Watching(github);

        Assert.StartsWith("GitHub limit until", Note(await Card(feeds)));
        Assert.Single(github.Asked);
    }

    [Fact]
    public async Task A_short_Retry_After_does_not_cut_a_later_reset()
    {
        var reset = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        var github = new GitHubFake(Answer("{}", HttpStatusCode.Forbidden,
            ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString()), ("retry-after", "60")));
        using var feeds = Watching(github);

        Assert.Equal($"GitHub limit until {reset.ToLocalTime():t}", Note(await Card(feeds)));
    }

    [Fact]
    public async Task Another_token_is_not_shown_what_the_last_one_read()
    {
        var github = new GitHubFake(Answer(Found), Answer(Shown, HttpStatusCode.OK, ("x-ratelimit-remaining", "0")));
        string token = Invented;
        using var feeds = Watching(github, () => token);
        await Card(feeds);

        token = "invented-replacement";
        var card = await Card(feeds);
        Assert.StartsWith("GitHub limit until", Note(card));
        Assert.Equal(0, card.GetProperty("list").GetArrayLength());
    }

    [Fact]
    public async Task Every_rejected_token_is_remembered()
    {
        var no = Answer("{}", HttpStatusCode.Unauthorized);
        var github = new GitHubFake(no, no);
        string token = Invented;
        using var feeds = Watching(github, () => token);
        await Card(feeds);
        token = "invented-replacement";
        await Card(feeds);

        token = Invented;
        Assert.Equal("GitHub rejected the token", Note(await Card(feeds)));
        Assert.Equal(2, github.Asked.Count);
    }

    [Fact]
    public async Task GraphQL_errors_sent_with_a_200_are_a_failure()
    {
        var github = new GitHubFake(Answer("""{"data":null,"errors":[{"type":"FORBIDDEN","message":"Not allowed here"}]}"""));
        using var feeds = Watching(github);

        var error = await Assert.ThrowsAsync<HttpRequestException>(feeds.PullRequests);
        Assert.Contains("Not allowed here", error.Message);
        Assert.DoesNotContain(Invented, error.ToString());
    }

    [Theory]
    [InlineData(" invented\r\n", "invented")]
    [InlineData("two words", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_something_shaped_like_a_token_is_used(string? stored, string? token) =>
        Assert.Equal(token, GitHubToken.Clean(stored));
}
