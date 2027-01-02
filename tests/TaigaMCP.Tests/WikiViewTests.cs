using System.Text;
using ModelContextProtocol;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiViewTests
{
    [Fact]
    public async Task OutlineOffsetsAreHeadingCountsAndIndicesRemainDocumentRelative()
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page(WikiFixtures.Laboratory)));
        var api = new WikiApi(fixture.Transport);
        var first = await api.GetPageAsync(123, 42, view: "outline", limit: 2);
        Assert.True(first.Partial);
        Assert.False(first.IsCompletePage);
        Assert.Equal(5, first.TotalLength);
        Assert.Equal(2, first.NextOffset);
        var last = await api.GetPageAsync(123, 42, view: "outline", offset: 2, expectedVersion: first.Version);
        Assert.Equal([3, 4, 5], last.Headings!.Select(h => h.Index));
        Assert.Equal(3, last.Headings![1].ParentIndex);
        Assert.Null(last.NextOffset);
        Assert.Null(last.Content);
        Assert.Equal(first.ContentHash, last.ContentHash);
    }

    [Fact]
    public async Task EmptyOutlineDoesNotFallBackToContent()
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page("private")));
        var api = new WikiApi(fixture.Transport);
        var outline = await api.GetPageAsync(123, 42, view: "outline");
        Assert.Empty(outline.Headings!);
        Assert.False(outline.Partial);
        Assert.False(outline.IsCompletePage);
        Assert.Null(outline.Content);
        var missing = await Assert.ThrowsAsync<ArgumentException>(() =>
            api.GetPageAsync(123, 42, view: "section", heading: "example"));
        Assert.DoesNotContain("private", missing.Message);
    }

    [Fact]
    public async Task ParserDepthFailuresAreSanitizedAndContentRemainsReadable()
    {
        var source = new string('>', 1024) + "private";
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page(source)));
        var api = new WikiApi(fixture.Transport);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => api.GetPageAsync(123, 42, view: "outline"));
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(source, (await api.GetPageAsync(123, 42)).Content);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("section")]
    public async Task ChunksReassembleExactSourceWithoutSplittingSurrogatesOrLineEndings(string view)
    {
        const string section = "## D67\r\n🚀a🚀b\r\n\té  \n### Sub\n|one|two|\r\n|---|---|\n|a|b|\n\n";
        const string source = "intro\n\n" + section + "## Next\n";
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page(source)));
        var api = new WikiApi(fixture.Transport);
        var expected = view == "content" ? source : section;
        var full = await api.GetPageAsync(123, 42);
        Assert.True(full.IsCompletePage);
        var assembled = new StringBuilder();
        int? offset = 0;
        while (offset.HasValue)
        {
            var chunk = await api.GetPageAsync(123, 42, view: view, heading: view == "section" ? "D67" : null,
                offset: offset.Value, limit: 2, expectedVersion: 12);
            Assert.Equal(assembled.Length, chunk.Offset);
            Assert.True(chunk.Partial);
            Assert.False(chunk.IsCompletePage);
            Assert.Equal(expected.Length, chunk.TotalLength);
            Assert.Equal(full.ContentHash, chunk.ContentHash);
            Assert.NotNull(chunk.Content);
            Assert.InRange(chunk.Content.Length, 1, 2);
            Assert.False(char.IsHighSurrogate(chunk.Content[^1]));
            Assert.False(char.IsLowSurrogate(chunk.Content[0]));
            Assert.NotEqual('\r', chunk.Content[^1]);
            assembled.Append(chunk.Content);
            offset = chunk.NextOffset;
            if (offset.HasValue) Assert.Equal(assembled.Length, offset);
        }
        Assert.Equal(expected, assembled.ToString());
    }

    [Fact]
    public async Task LargePagesAreExplicitlyPartialAndRequireVersionedContinuation()
    {
        var source = new string('x', WikiPageContract.DefaultLimit) + "last";
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page(source)));
        var api = new WikiApi(fixture.Transport);
        var first = await api.GetPageAsync(123, 42);
        Assert.True(first.Partial);
        Assert.False(first.IsCompletePage);
        Assert.Equal(16_384, first.NextOffset);
        Assert.Equal(source[..16_384], first.Content);
        var last = await api.GetPageAsync(123, 42, offset: first.NextOffset!.Value, expectedVersion: first.Version);
        Assert.Equal("last", last.Content);
        Assert.True(last.Partial);
        Assert.Null(last.NextOffset);
        Assert.False(last.IsCompletePage);
    }

    [Theory]
    [InlineData("outline", 0)]
    [InlineData("content", 2)]
    [InlineData("section", 2)]
    public async Task VersionMismatchStopsBeforeReturningAnyNewContent(string view, int offset)
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page("## private\nnew", version: 13)));
        var error = await Assert.ThrowsAsync<McpException>(() => new WikiTools(new WikiApi(fixture.Transport))
            .GetWikiPage(123, 42, view: view, headingIndex: view == "section" ? 1 : null,
                offset: offset, expectedVersion: 12));
        Assert.Contains("version conflict", error.Message);
        Assert.DoesNotContain("private", error.Message);
    }

    [Theory]
    [InlineData("content", null, null, -1, null, null)]
    [InlineData("content", null, null, 1, null, null)]
    [InlineData("content", null, null, 0, 1, null)]
    [InlineData("content", null, null, 0, 32769, null)]
    [InlineData("outline", null, null, 0, 0, null)]
    [InlineData("outline", null, null, 0, 129, null)]
    [InlineData("outline", null, null, 0, null, -1)]
    [InlineData("outline", "D67", null, 0, null, null)]
    [InlineData("content", null, 1, 0, null, null)]
    [InlineData("section", " ", null, 0, null, null)]
    [InlineData("section", null, null, 0, null, null)]
    [InlineData("section", "D67", 1, 0, null, null)]
    [InlineData("section", null, 0, 0, null, null)]
    public async Task InvalidViewsFailBeforeHttp(string view, string? title, int? index, int offset, int? limit, int? version)
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => new WikiApi(fixture.Transport)
            .GetPageAsync(123, 42, null, view, title, index, offset, limit, version));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public async Task InvalidOffsetsFailSafely(int offset)
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page("🚀\r\n")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new WikiApi(fixture.Transport).GetPageAsync(123, 42, offset: offset, expectedVersion: 12));
    }

    [Fact]
    public async Task SlugAloneCannotPinAContinuationToItsOriginalPage()
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new WikiApi(fixture.Transport).GetPageAsync(123, slug: "roadmap", offset: 1, expectedVersion: 12));
        Assert.Empty(handler.Requests);
    }
}
