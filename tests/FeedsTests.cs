using System.Text.Json;
using DeskCards;
using Xunit;

namespace DeskCards.Tests;

public class LastWordTests
{
    [Theory]
    [InlineData("Shall I start with the parser?", "Shall I start with the parser?")]
    [InlineData("Done.\n\n**Do you want dark mode as well?** I'd say yes.", "Do you want dark mode as well?")]
    [InlineData("When the build finishes, should I tag it? Tagging is quick.", "When the build finishes, should I tag it?")]
    [InlineData("Which colour do you prefer for the header?", "Which colour do you prefer for the header?")]
    [InlineData("Which one should I take?\n\n1. The small fix\n2. The rewrite", "Which one should I take?")]
    [InlineData("Want me to rename it to \"Sample\"?", "Want me to rename it to \"Sample\"?")]
    [InlineData("Should I drop the `is_ready?` helper?", "Should I drop the is_ready? helper?")]
    [InlineData("Want me to run it?\n\nIf not, I'll leave it.", "Want me to run it?")]
    public void AQuestionForTheReaderIsAsked(string message, string question) =>
        Assert.Equal((question, true), Feeds.LastWord(message));

    [Theory]
    [InlineData("Sam: \"should we paint the shed green this year?\"")]
    [InlineData("The check reads your note, then decides: is this worth keeping for you?")]
    [InlineData("It checks one thing: do you already have this?")]
    [InlineData("> Can you do it today?\n\nDone, it is in place.")]
    [InlineData("The open issue says “should we drop it?” and nobody replied.")]
    [InlineData("Why did it fail? Because the disk was full.")]
    [InlineData("Would you lose data? No, the copy runs first.")]
    [InlineData("Should I retry? I did, and it passed.\n\nEverything is merged.")]
    [InlineData("The expression is `items?.Count` and it is fine.")]
    [InlineData("All set.\n\n```\nDo you want this?\n```")]
    [InlineData("[Thinking]\nShould I ask them?\n[/Thinking]\nDone.")]
    [InlineData("Listing the files.\n[Bash: check]\n$ echo do you want this?")]
    public void OtherQuestionMarksAreNot(string message) => Assert.False(Feeds.LastWord(message).Asked);

    [Fact]
    public void WithoutAQuestionTheClosingLineIsShown() =>
        Assert.Equal(("The tests pass.", false), Feeds.LastWord("## Result\n\nThe tests **pass**.\n"));
}

public class PullRequestTests
{
    private static string Sample(string checks = "SUCCESS", string mergeable = "MERGEABLE", string review = "", bool draft = false) =>
        JsonSerializer.Serialize(new
        {
            number = 7, title = "Sample change", url = "https://example.test/7", updatedAt = "2026-01-02T03:04:05Z", isDraft = draft,
            mergeable, reviewDecision = review, repository = new { name = "sample" },
            commits = new { nodes = new[] { new { commit = new { statusCheckRollup = checks.Length == 0 ? null : new { state = checks } } } } },
        });

    [Theory]
    [InlineData("FAILURE", "CONFLICTING", "", false, "Conflicts")]
    [InlineData("ERROR", "MERGEABLE", "CHANGES_REQUESTED", false, "Checks failed")]
    [InlineData("PENDING", "MERGEABLE", "CHANGES_REQUESTED", false, "Changes asked")]
    [InlineData("PENDING", "MERGEABLE", "", true, "Checks running")]
    [InlineData("SUCCESS", "MERGEABLE", "", true, "Draft")]
    [InlineData("SUCCESS", "MERGEABLE", "REVIEW_REQUIRED", false, "Needs review")]
    [InlineData("SUCCESS", "MERGEABLE", "APPROVED", false, "Ready to merge")]
    [InlineData("", "MERGEABLE", "", false, "No checks")]
    public void TheMostPressingStateWins(string checks, string mergeable, string review, bool draft, string state)
    {
        using var document = JsonDocument.Parse(Sample(checks, mergeable, review, draft));
        Assert.Equal(state, Feeds.PullRequestState(document.RootElement));
    }

    [Fact]
    public void TheCardCanBeSentAfterTheResponseIsDisposed()
    {
        object card;
        using (var document = JsonDocument.Parse($"[{Sample()}]")) card = Feeds.PullRequestCard(3, document.RootElement);
        Assert.Contains("\"state\":\"Ready to merge\"", JsonSerializer.Serialize(card));
    }
}

public class RetryTests
{
    [Theory]
    [InlineData(false, 1, 180, 10)]
    [InlineData(false, 4, 180, 180)]
    [InlineData(true, 1, 180, 180)]
    public void OnlyAFirstReadIsRetriedSoon(bool everRead, int failures, int interval, int wait) =>
        Assert.Equal(wait, Feeds.RetryAfter(everRead, failures, interval));

    [Fact]
    public void LastWord_skips_hidden_bookkeeping() =>
        Assert.Equal(("The shelf is up.", false), Feeds.LastWord("The shelf is up.\n\n<memory-citation>\n<entry>notes.md</entry>\n</memory-citation>"));
}
