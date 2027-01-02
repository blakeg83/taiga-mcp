using TaigaMCP.Api;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiEditTests
{
    private static WikiDocument Page(string source) => new(42, 123, "lab", 12, source);

    [Fact]
    public void OrdinalReplacementPreservesEveryOtherSourceCharacter()
    {
        const string prefix = "\t# 原文 🚀\r\nCafe\u0301  \nCafé\n\n";
        const string target = "## D66 — Fuel \r\n\r\n  Keep text.";
        const string replacement = "## D66 — Fuel \r\n\r\n  Clarify ✨.";
        const string suffix = "\r\n" + WikiFixtures.Observation;
        var page = Page(prefix + target + suffix);
        var edit = new WikiEdit(12, page.ContentHash, target, replacement);
        edit.Validate();
        Assert.Equal(prefix + replacement + suffix, edit.Apply(page));
        Assert.Equal(prefix + target + suffix, page.Content);
    }

    [Theory]
    [InlineData("# page\nCafe\u0301", "Café", "not found")]
    [InlineData("# page\nneedle", "Needle", "not found")]
    [InlineData("# page\r\nneedle", "page\nneedle", "not found")]
    [InlineData("# page\ntext text", "text", "ambiguous")]
    [InlineData("# page\naaa", "aa", "ambiguous")]
    [InlineData("whole", "whole", "entire page")]
    [InlineData("\r\n  whole  \n", "whole", "entire page")]
    [InlineData("\uFEFF  whole\n", "whole", "entire page")]
    public void InvalidTargetsAreRejectedWithoutEchoingTheSource(string content, string target, string message)
    {
        var page = Page(content);
        var edit = new WikiEdit(12, page.ContentHash, target, "private");
        edit.Validate();
        var error = Assert.Throws<ArgumentException>(() => edit.Apply(page));
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public void OversizedResultIsRejected()
    {
        var page = Page("prefix:" + new string('x', WikiPageContract.MaxDocumentLength - 7));
        var edit = new WikiEdit(12, page.ContentHash, "prefix", "longer prefix");
        edit.Validate();
        Assert.Throws<ArgumentException>(() => edit.Apply(page));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AConcurrentChangeInvalidatesAnIndependentEditEvenWithTheSameVersion(bool versionAdvanced)
    {
        var original = Page(WikiFixtures.Laboratory);
        var proposal = new WikiEdit(12, original.ContentHash, "Reduce stored fuel", "Lower the stored fuel");
        proposal.Validate();
        var current = new WikiDocument(42, 123, "lab", versionAdvanced ? 13 : 12,
            original.Content.Replace("Observation cannot", "Recording must never"));
        var error = Assert.Throws<TaigaRequestException>(() => proposal.Apply(current));
        Assert.Contains("conflict", error.Message);
        Assert.Contains(current.Version.ToString(), error.Message);
        Assert.Contains("Recording must never", current.Content);
        Assert.Contains("Lower the stored fuel", proposal.Apply(original));
    }
}
