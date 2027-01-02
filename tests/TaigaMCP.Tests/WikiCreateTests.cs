using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiCreateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerCancellationDuringWriteOrVerificationStopsFurtherRequests(bool duringPost)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var writes = 0;
        var lookups = 0;
        var handler = new AsyncHttpHandler(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auth")) return WikiFixtures.Json("""{"auth_token":"synthetic"}""");
            if (path == WikiFixtures.BySlug)
            {
                lookups++;
                return WikiFixtures.Json(WikiFixtures.Missing, HttpStatusCode.NotFound);
            }
            if (request.Method == HttpMethod.Post)
            {
                writes++;
                if (!duringPost) return WikiFixtures.Json(WikiFixtures.Page(), HttpStatusCode.Created);
            }
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var fixture = TaigaTestClient.Create(handler);
        var pending = new WikiTools(new WikiApi(fixture.Transport))
            .CreateWikiPage(123, "roadmap", WikiFixtures.Markdown, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("may already have applied", error.Message);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, writes);
        Assert.Equal(1, lookups);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task AmbiguousCreationDoesNotTrustAnotherWritersPageOrRetry(HttpStatusCode status)
    {
        var lookups = 0;
        var handler = new FakeHttpMessageHandler()
            .AddRoute(HttpMethod.Get, WikiFixtures.BySlug, _ => ++lookups == 1
                ? WikiFixtures.Json(WikiFixtures.Missing, HttpStatusCode.NotFound)
                : WikiFixtures.Json(WikiFixtures.Page("private"), status))
            .AddExceptionRoute(HttpMethod.Post, WikiFixtures.Path, new IOException("private"));
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<McpException>(() =>
            new WikiTools(new WikiApi(fixture.Transport)).CreateWikiPage(123, "roadmap", WikiFixtures.Markdown));
        Assert.Contains("may already have applied", error.Message);
        Assert.Contains(status == HttpStatusCode.OK ? "different Markdown" : "Verification failed", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], Requests(handler).Select(r => r.Method));
    }

    [Fact]
    public async Task InvalidArgumentsNeverAuthenticate()
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        var tools = new WikiTools(new WikiApi(fixture.Transport));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(-1, "a", "text"));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(123, " ", "text"));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(123, "a", "\t"));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(123, "a", "\ud800"));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(123, new string('x', 501), "text"));
        await Assert.ThrowsAsync<McpException>(() => tools.CreateWikiPage(123, "a",
            new string('x', WikiPageContract.MaxDocumentLength + 1)));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"id":42,"project":456,"slug":"roadmap","version":1,"content":"private"}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"detail":"private"}""")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}")]
    [InlineData(HttpStatusCode.NotFound, "<html>private</html>")]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.PermissionDenied"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_message":"private"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_message":"No Project matches the given query."}""")]
    [InlineData(HttpStatusCode.NotFound, """{"detail":"Not found."}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.NotFound"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.NotFound","_error_message":"Not found."}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.NotFound","_error_message":"Not found"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.NotFound","_error_message":false}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_type":"taiga.base.exceptions.NotFound","_error_message":"private"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"_error_message":"private","_error_message":"No WikiPage matches the given query."}""")]
    public async Task UncertainOrForbiddenLookupNeverCreates(HttpStatusCode status, string body)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.BySlug, body, status)
            .AddJsonRoute(HttpMethod.Post, WikiFixtures.Path, "{}", HttpStatusCode.Forbidden);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<McpException>(() =>
            new WikiTools(new WikiApi(fixture.Transport)).CreateWikiPage(123, "roadmap", "new text"));
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(HttpMethod.Get, Assert.Single(Requests(handler)).Method);
    }

    [Theory]
    [InlineData("wrong-media-type")]
    [InlineData("oversized")]
    [InlineData("truncated")]
    public async Task MissingPageResponseMustBeCompleteJson(string failure)
    {
        var handler = new FakeHttpMessageHandler().AddRoute(HttpMethod.Get, WikiFixtures.BySlug, _ =>
        {
            if (failure == "wrong-media-type")
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(WikiFixtures.Missing) };
            var body = failure == "oversized" ? WikiFixtures.Missing.PadRight(4096) + "private" : WikiFixtures.Missing;
            var response = WikiFixtures.Json(body, HttpStatusCode.NotFound);
            if (failure == "truncated") response.Content.Headers.ContentLength = 5000;
            return response;
        });
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", "new text"));
        Assert.Contains("did not confirm", error.Message);
        Assert.Equal(HttpMethod.Get, Assert.Single(Requests(handler)).Method);
    }

    [Theory]
    [InlineData(WikiFixtures.Missing)]
    [InlineData("""{"_error_type":"taiga.base.exceptions.NotFound","_error_message":"No WikiPage matches the given query."}""")]
    public async Task WikiPageSpecificNotFoundResponseAllowsCreation(string missing)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.BySlug, missing, HttpStatusCode.NotFound)
            .AddJsonRoute(HttpMethod.Post, WikiFixtures.Path, WikiFixtures.Page(), HttpStatusCode.Created)
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.Path + "/42", WikiFixtures.Page());
        using var fixture = TaigaTestClient.Create(handler);
        var result = await new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown);
        Assert.True(result.Verified);
        Assert.Single(Requests(handler), r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Authentication404CannotConfirmPageAbsence()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Post, "/api/v1/auth", WikiFixtures.Missing, HttpStatusCode.NotFound);
        using var fixture = TaigaTestClient.Create(handler);
        await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", "new text"));
        Assert.Single(handler.Requests);
        Assert.Empty(Requests(handler));
    }

    [Theory]
    [InlineData(WikiFixtures.Markdown)]
    [InlineData("unrelated")]
    public async Task ExistingPageAlwaysBlocksCreation(string existing)
    {
        var handler = WikiFixtures.Get(WikiFixtures.Page(existing), "/by_slug");
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown));
        Assert.Contains("already exists", error.Message);
        Assert.Equal(HttpMethod.Get, Assert.Single(Requests(handler)).Method);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RaceOrPermissionRejectionDoesNotRetryOrRename(HttpStatusCode status)
    {
        var handler = Available().AddJsonRoute(HttpMethod.Post, WikiFixtures.Path, """{"slug":["private"]}""", status);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown));
        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post], Requests(handler).Select(r => r.Method));
    }

    [Fact]
    public async Task Received401AllowsOnlyOneIdenticalPostReplay()
    {
        var posts = 0;
        var handler = Available()
            .AddJsonRoute(HttpMethod.Post, "/api/v1/auth/refresh", """{"auth_token":"refreshed"}""")
            .AddRoute(HttpMethod.Post, WikiFixtures.Path, _ => ++posts == 1
                ? WikiFixtures.Json("{}", HttpStatusCode.Unauthorized)
                : WikiFixtures.Json(WikiFixtures.Page(), HttpStatusCode.Created))
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.Path + "/42", WikiFixtures.Page());
        using var fixture = TaigaTestClient.Create(handler);
        var result = await new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown);
        Assert.True(result.Verified);
        var writes = Requests(handler).Where(r => r.Method == HttpMethod.Post).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal(writes[0].BodyBytes, writes[1].BodyBytes);
        Assert.Equal("Bearer refreshed", Assert.Single(writes[1].Headers["Authorization"]));
    }

    private static FakeHttpMessageHandler Available()
        => new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, WikiFixtures.BySlug,
            WikiFixtures.Missing, HttpStatusCode.NotFound);

    private static RecordedHttpRequest[] Requests(FakeHttpMessageHandler handler)
        => handler.Requests.Where(r => r.Uri.AbsolutePath.StartsWith(WikiFixtures.Path, StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task ExactSlugGuardAndReadBackSubmitOnlyTheApprovedPage()
    {
        const string slug = "café+#&";
        var page = WikiFixtures.Page(slug: slug);
        var handler = Available()
            .AddJsonRoute(HttpMethod.Post, WikiFixtures.Path, page, HttpStatusCode.Created)
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.Path + "/42", page);
        using var fixture = TaigaTestClient.Create(handler);
        var result = await new WikiApi(fixture.Transport).CreatePageAsync(123, slug, WikiFixtures.Markdown);
        Assert.True(result.Verified);
        Assert.Equal("created", result.Operation);
        Assert.Equal(42, result.Id);
        Assert.Equal(123, result.Project);
        Assert.Equal(12, result.Version);
        Assert.Equal(slug, result.Slug);
        Assert.Equal(64, result.ContentHash.Length);
        var calls = Requests(handler);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], calls.Select(r => r.Method));
        Assert.Equal("/api/v1/wiki/by_slug?project=123&slug=caf%C3%A9%2B%23%26", calls[0].Uri.PathAndQuery);
        Assert.Equal("/api/v1/wiki", calls[1].Uri.PathAndQuery);
        Assert.Equal("/api/v1/wiki/42", calls[2].Uri.PathAndQuery);
        var body = JsonSerializer.Deserialize<JsonElement>(calls[1].Body);
        Assert.Equal(["content", "project", "slug"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(WikiFixtures.Markdown, body.GetProperty("content").GetString());
        Assert.Equal(123, body.GetProperty("project").GetInt32());
        Assert.Equal(slug, body.GetProperty("slug").GetString());
    }

    [Theory]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("malformed")]
    [InlineData("missing-version")]
    [InlineData("wrong-slug")]
    [InlineData("wrong-project")]
    [InlineData("server-error")]
    [InlineData("redirect")]
    [InlineData("unexpected-status")]
    public async Task AmbiguousPostReconcilesBySlugWithoutClaimingSuccessOrReplaying(string failure)
    {
        var lookups = 0;
        var handler = new FakeHttpMessageHandler()
            .AddRoute(HttpMethod.Get, WikiFixtures.BySlug, _ => ++lookups == 1
                ? WikiFixtures.Json(WikiFixtures.Missing, HttpStatusCode.NotFound)
                : WikiFixtures.Json(WikiFixtures.Page()))
            .AddRoute(HttpMethod.Post, WikiFixtures.Path, _ => failure switch
            {
                "network" => throw new HttpRequestException("private"),
                "timeout" => throw new TaskCanceledException("private", new TimeoutException()),
                "malformed" => WikiFixtures.Json("{private", HttpStatusCode.Created),
                "missing-version" => WikiFixtures.Json("{}", HttpStatusCode.Created),
                "wrong-slug" => WikiFixtures.Json(WikiFixtures.Page(slug: "private"), HttpStatusCode.Created),
                "wrong-project" => WikiFixtures.Json(WikiFixtures.Page(project: 456), HttpStatusCode.Created),
                "server-error" => WikiFixtures.Json("private", HttpStatusCode.BadGateway),
                "redirect" => WikiFixtures.Json("private", HttpStatusCode.SeeOther),
                _ => WikiFixtures.Json(WikiFixtures.Page(), HttpStatusCode.Accepted)
            });
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown));
        Assert.Contains("may already have applied", error.Message);
        Assert.Contains("matches the requested Markdown", error.Message);
        Assert.Contains("unverified", error.Message);
        if (failure == "redirect") Assert.Equal(HttpStatusCode.SeeOther, error.StatusCode);
        Assert.DoesNotContain("private", error.Message);
        var calls = Requests(handler);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], calls.Select(r => r.Method));
        Assert.Equal(calls[0].Uri, calls[2].Uri);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("slug")]
    [InlineData("content")]
    [InlineData("normalized-response")]
    [InlineData("page-id")]
    [InlineData("missing")]
    public async Task VerificationFailuresKeepWriteUncertainty(string difference)
    {
        var post = difference == "normalized-response"
            ? WikiFixtures.Page(WikiFixtures.Markdown.Trim()) : WikiFixtures.Page();
        var read = difference switch
        {
            "version" => WikiFixtures.Page(version: 13),
            "slug" => WikiFixtures.Page(slug: "private"),
            "content" => WikiFixtures.Page(WikiFixtures.Markdown.Replace("\r\n", "\n")),
            "page-id" => WikiFixtures.Page(id: 99),
            _ => WikiFixtures.Page()
        };
        var handler = Available()
            .AddJsonRoute(HttpMethod.Post, WikiFixtures.Path, post, HttpStatusCode.Created)
            .AddJsonRoute(HttpMethod.Get, WikiFixtures.Path + "/42", read,
                difference == "missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new WikiApi(fixture.Transport).CreatePageAsync(123, "roadmap", WikiFixtures.Markdown));
        Assert.Contains("may already have applied", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(3, Requests(handler).Length);
        Assert.Single(Requests(handler), r => r.Method == HttpMethod.Post);
    }
}
