using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiReadTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationReachesTheInFlightRequest(bool list)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new AsyncHttpHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/auth"))
                return AuthenticationTests.Json("""{"auth_token":"synthetic"}""");
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var fixture = TaigaTestClient.Create(handler);
        using var cancellation = new CancellationTokenSource();
        var tools = new WikiTools(new WikiApi(fixture.Transport));
        var pending = list
            ? tools.ListWikiPages(123, cancellationToken: cancellation.Token)
            : tools.GetWikiPage(123, 42, cancellationToken: cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ListReturnsOnlyMetadataForTheSelectedPage()
    {
        var handler = new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, WikiFixtures.Path,
            """
            [{"id":1,"project":123,"slug":"one","version":0,"modified_date":"2026-10-03T10:20:00Z",
              "html":"private","content":"private","project_extra_info":{"name":"private"}},
             {"id":2,"project":123,"slug":"two"}]
            """, headers: new Dictionary<string, string>
            {
                ["x-pagination-next"] = "?project=123&page=4",
                ["x-pagination-count"] = "11"
            });
        using var fixture = TaigaTestClient.Create(handler);
        var result = await new WikiTools(new WikiApi(fixture.Transport)).ListWikiPages(123, 3);
        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Get);
        Assert.Equal("/api/v1/wiki?project=123&page=3", request.Uri.PathAndQuery);
        Assert.Equal("Bearer " + TaigaTestClient.Token, Assert.Single(request.Headers["Authorization"]));
        Assert.DoesNotContain("private", result);
        var page = JsonSerializer.Deserialize<JsonElement>(result);
        Assert.Equal(3, page.GetProperty("page").GetInt32());
        Assert.Equal(11, page.GetProperty("total").GetInt32());
        Assert.Equal(4, page.GetProperty("next_page").GetInt32());
        Assert.True(page.GetProperty("has_more").GetBoolean());
        var items = page.GetProperty("items");
        Assert.Equal(0, items[0].GetProperty("version").GetInt32());
        Assert.Equal("2026-10-03T10:20:00Z", items[0].GetProperty("modified_date").GetString());
        Assert.Equal(["id", "project", "slug"], items[1].EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("""[{"id":0,"project":123,"slug":"private"}]""")]
    [InlineData("""[{"id":1,"project":123,"slug":"ok"},{"id":2,"project":777,"slug":"private"}]""")]
    [InlineData("""[{"id":1,"project":123,"slug":"   "}]""")]
    [InlineData("""[{"id":1,"project":123,"project":123,"slug":"private"}]""")]
    [InlineData("""[{"id":1,"project":123,"slug":"private","version":-1}]""")]
    public async Task ListRejectsAnInvalidPageWithoutReturningPartialResults(string json)
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(json, ""));
        var error = await Assert.ThrowsAsync<McpException>(() =>
            new WikiTools(new WikiApi(fixture.Transport)).ListWikiPages(123));
        Assert.DoesNotContain("private", error.Message);
    }

    [Theory]
    [InlineData(null, "/api/v1/wiki/42")]
    [InlineData("a&? /#é+", "/api/v1/wiki/by_slug?project=123&slug=a%26%3F%20%2F%23%C3%A9%2B")]
    public async Task DetailChecksIdentityAndReturnsExactMarkdown(string? slug, string route)
    {
        var json = WikiFixtures.Page(slug: slug ?? "renamed");
        var handler = WikiFixtures.Get(json, slug is null ? "/42" : "/by_slug");
        using var fixture = TaigaTestClient.Create(handler);
        var result = await new WikiTools(new WikiApi(fixture.Transport))
            .GetWikiPage(123, slug is null ? 42 : null, slug);
        Assert.Equal(route, Assert.Single(handler.Requests, r => r.Method == HttpMethod.Get).Uri.PathAndQuery);
        Assert.DoesNotContain("private-rendered-sentinel", result);
        var page = JsonSerializer.Deserialize<JsonElement>(result);
        Assert.Equal(42, page.GetProperty("id").GetInt32());
        Assert.Equal(123, page.GetProperty("project").GetInt32());
        Assert.Equal(12, page.GetProperty("version").GetInt32());
        Assert.Equal(slug ?? "renamed", page.GetProperty("slug").GetString());
        Assert.Equal("content", page.GetProperty("view").GetString());
        Assert.Equal(WikiFixtures.Markdown, page.GetProperty("content").GetString());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(WikiFixtures.Markdown))).ToLowerInvariant(),
            page.GetProperty("content_hash").GetString());
    }

    [Fact]
    public async Task EmptyPagesAndVersionZeroAreValid()
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page("", version: 0)));
        var page = await new WikiApi(fixture.Transport).GetPageAsync(123, 42);
        Assert.Equal(0, page.Version);
        Assert.Equal("", page.Content);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", page.ContentHash);
    }

    [Theory]
    [InlineData("""{"id":1,"project":123,"slug":"x","version":0,"content":"private"}""")]
    [InlineData("""{"id":42,"project":1,"slug":"x","version":0,"content":"private"}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","content":"private"}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","version":"0","content":"private"}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","version":0,"content":null}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","version":0,"html":"private"}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","version":0,"content":"private","content":"safe"}""")]
    [InlineData("""{"id":42,"project":123,"slug":"x","version":0,"content":"\uD800"}""")]
    [InlineData("{bad json")]
    public async Task DetailRejectsMismatchedOrMalformedData(string json)
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(json));
        var exception = await Assert.ThrowsAsync<McpException>(
            () => new WikiTools(new WikiApi(fixture.Transport)).GetWikiPage(123, 42));
        Assert.DoesNotContain("private", exception.Message);
    }

    [Fact]
    public async Task SlugMustMatchExactly()
    {
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(WikiFixtures.Page("private"), "/by_slug"));
        var error = await Assert.ThrowsAsync<TaigaRequestException>(
            () => new WikiApi(fixture.Transport).GetPageAsync(123, slug: "Roadmap"));
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task InvalidArgumentsNeverAuthenticate()
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        var tools = new WikiTools(new WikiApi(fixture.Transport));
        await Assert.ThrowsAsync<McpException>(() => tools.ListWikiPages(0));
        await Assert.ThrowsAsync<McpException>(() => tools.ListWikiPages(123, -1));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(0, 42));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(123));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(123, 0));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(123, 42, "x"));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(123, slug: " "));
        await Assert.ThrowsAsync<McpException>(() => tools.GetWikiPage(123, 42, view: "html"));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.PartialContent)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task UnexpectedResponsesRetainStatusWithoutTheBody(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Post, "/api/v1/auth/refresh", """{"auth_token":"replacement"}""")
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.Path + "/42", WikiFixtures.Page("private"), status);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<McpException>(
            () => new WikiTools(new WikiApi(fixture.Transport)).GetWikiPage(123, 42));
        Assert.Contains(((int)status).ToString(), error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(status == HttpStatusCode.Unauthorized ? 2 : 1, handler.Requests.Count(r => r.Method == HttpMethod.Get));
    }

    [Fact]
    public async Task TransportFailuresAreSanitized()
    {
        var handler = new FakeHttpMessageHandler()
            .AddExceptionRoute(HttpMethod.Get, WikiFixtures.Path, new HttpRequestException("private"));
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<McpException>(
            () => new WikiTools(new WikiApi(fixture.Transport)).ListWikiPages(123));
        Assert.Contains("transport failure", error.Message);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task OversizedDocumentIsNeverSilentlyTruncated()
    {
        var page = WikiFixtures.Page(new string('s', WikiPageContract.MaxDocumentLength + 1));
        using var fixture = TaigaTestClient.Create(WikiFixtures.Get(page));
        var error = await Assert.ThrowsAsync<TaigaRequestException>(
            () => new WikiApi(fixture.Transport).GetPageAsync(123, 42));
        Assert.Contains("size", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(11)]
    [InlineData(1)]
    public async Task BoundedTransportRejectsOversizedOrIncompleteBodies(int? length)
    {
        var handler = new FakeHttpMessageHandler().AddRoute(HttpMethod.Get, WikiFixtures.Path, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]  ") };
            response.Content.Headers.ContentLength = length;
            return response;
        });
        using var fixture = TaigaTestClient.Create(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "wiki");
        await Assert.ThrowsAsync<TaigaRequestException>(
            () => fixture.Transport.ReadWithHeadersAsync(request, maxResponseBytes: length == 1 ? 4 : 3));
    }
}
