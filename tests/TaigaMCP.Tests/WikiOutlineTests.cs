using TaigaMCP.Api;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiOutlineTests
{
    [Fact]
    public void TabSeparatedAtxTitleDoesNotIncludeTextFromAnotherSection()
    {
        const string section = "  ##\tD67 **Observe** ###\r\nbody\r\n";
        const string source = "# Private notes\n## D66\nother\n" + section + "## Next";
        var headings = WikiOutline.Parse(source, default);
        Assert.Equal("D67 **Observe**", headings[2].Title);
        var (heading, end) = WikiOutline.Resolve(headings, source.Length, "D67 **Observe**", null);
        Assert.Equal(section, source[heading.Start..end]);
    }

    [Fact]
    public void SetextSectionStartsAfterPrecedingLinkDefinitions()
    {
        const string first = "# D66\r\n[details][d]\r\n\r\n[d]: https://example.org/d66\r\n";
        const string second = "D67\r\n===\r\nbody";
        const string source = first + second;
        var headings = WikiOutline.Parse(source, default);
        var (heading, end) = WikiOutline.Resolve(headings, source.Length, null, 1);
        Assert.Equal(first, source[heading.Start..end]);
        Assert.Equal(second, source[headings[1].Start..]);
    }

    [Fact]
    public void ExactSectionIncludesSubheadingsAndStopsBeforePeerIndentation()
    {
        const string section = "  ## D67\r\nbody  \n#### Child\nno changes\n\n";
        const string source = "# Home\n## D66\r\nother\n" + section + "  ## D68\nnext";
        var headings = WikiOutline.Parse(source, default);
        var (heading, end) = WikiOutline.Resolve(headings, source.Length, "D67", null);
        Assert.Equal(section, source[heading.Start..end]);
        Assert.Equal((heading, end), WikiOutline.Resolve(headings, source.Length, null, 3));
    }

    [Fact]
    public void DuplicateTitlesRequireAnIndexAndMissingSectionsFail()
    {
        const string source = "## Same\nfirst\n## Same\nsecond";
        var headings = WikiOutline.Parse(source, default);
        Assert.Throws<ArgumentException>(() => WikiOutline.Resolve(headings, source.Length, "Same", null));
        Assert.Throws<ArgumentException>(() => WikiOutline.Resolve(headings, source.Length, "same", null));
        Assert.Throws<ArgumentException>(() => WikiOutline.Resolve(headings, source.Length, null, 3));
        var (heading, end) = WikiOutline.Resolve(headings, source.Length, null, 2);
        Assert.Equal("## Same\nsecond", source[heading.Start..end]);
    }

    [Fact]
    public void HierarchyUsesSourcePositionsAndSkipsCodeAndQuotedExamples()
    {
        const string source = "  Project\r\n  =======\r\n\r\n  ### D66 **Fuel** ###  \n" +
            "    # indented code\n\n~~~md\n## ignored\n~~~\n\n" +
            "\x60\x60\x60\x60 md\n\x60\x60\x60\n## still code\n\x60\x60\x60\x60\n\n" +
            "> # quote\n\n- ## list example\n\n#### D67\n\nCases\n-----\n# End";
        var headings = WikiOutline.Parse(source, default);
        Assert.Equal(["Project", "D66 **Fuel**", "D67", "Cases", "End"], headings.Select(h => h.Title));
        Assert.Equal([1, 3, 4, 2, 1], headings.Select(h => h.Level));
        Assert.Equal([null, 1, 2, 1, null], headings.Select(h => h.ParentIndex));
        Assert.Equal(0, headings[0].Start);
        Assert.Equal(source.IndexOf("  ### D66", StringComparison.Ordinal), headings[1].Start);
        Assert.Equal(source.IndexOf("Cases", StringComparison.Ordinal), headings[3].Start);
    }

    [Fact]
    public void EmptyAndLongHeadingsRetainUniqueSelectors()
    {
        var title = new string('b', 511) + "🚀";
        var headings = WikiOutline.Parse("##\n## " + title + "\n##\n", default);
        Assert.Equal([1, 2, 3], headings.Select(h => h.Index));
        var preview = headings[1].Describe();
        Assert.True(preview.TitleTruncated);
        Assert.Equal(title[..511], preview.Title);
        Assert.Equal(title, headings[1].Title);
        Assert.Equal("", headings[0].Title);
    }
}
