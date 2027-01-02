using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TaigaMCP.Api;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WikiUpdateTests
{
    private const string PageRoute = WikiFixtures.Path + "/42";
    private const string Old = "Reduce stored fuel";
    private const string Replacement = "Lower the stored fuel";
    private static readonly string Original = WikiFixtures.Laboratory;
    private static readonly string Edited = Original.Replace(Old, Replacement, StringComparison.Ordinal);

    private static string Hash(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    public async Task ReceivedConflictRemainsDefinitiveWhenItsBodyCannotBeRead(HttpStatusCode status)
    {
        var handler = WikiFixtures.Get(WikiFixtures.Page(Original))
            .AddRoute(HttpMethod.Patch, PageRoute, _ => new HttpResponseMessage(status)
            {
                Content = new StreamContent(new InterruptedStream())
            });
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Equal(status, error.StatusCode);
        Assert.Contains("Wiki conflict", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], handler.Requests.Skip(1).Select(r => r.Method));
    }

    private sealed class InterruptedStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => throw new IOException("private");
    }

    [Fact]
    public async Task FailedReauthenticationAfter401DoesNotReportAConflictWithThePage()
    {
        var logins = 0;
        var handler = WikiFixtures.Get(WikiFixtures.Page(Original))
            .AddRoute(HttpMethod.Post, "/api/v1/auth", _ => ++logins == 1
                ? WikiFixtures.Json("""{"auth_token":"synthetic"}""")
                : WikiFixtures.Json("""{"version":["private"]}""", HttpStatusCode.BadRequest))
            .AddJsonRoute(HttpMethod.Patch, PageRoute, "{}", HttpStatusCode.Unauthorized);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.DoesNotContain("Wiki conflict", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(2, logins);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    public async Task ConcurrentD67ChangeRejectsD66PatchWithoutRefreshOrResubmission(HttpStatusCode status)
    {
        var reachedPatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = WikiFixtures.Page(Original);
        var reads = 0;
        var patches = 0;
        var handler = new AsyncHttpHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/auth"))
                return WikiFixtures.Json("""{"auth_token":"synthetic"}""");
            Assert.Equal(PageRoute, request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                return WikiFixtures.Json(state);
            }

            Assert.Equal(HttpMethod.Patch, request.Method);
            patches++;
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
            reachedPatch.SetResult();
            await releasePatch.Task.WaitAsync(token);
            var stored = JsonSerializer.Deserialize<JsonElement>(state);
            if (body.GetProperty("version").GetInt32() != stored.GetProperty("version").GetInt32())
                return WikiFixtures.Json("""{"version":["private"]}""", status);
            state = WikiFixtures.Page(body.GetProperty("content").GetString()!, version: 14);
            return WikiFixtures.Json(state);
        });
        using var fixture = TaigaTestClient.Create(handler);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement, timeout.Token);
        await reachedPatch.Task.WaitAsync(timeout.Token);
        var human = WikiFixtures.Page(Original.Replace("Observation cannot", "Observing must never"), version: 13);
        state = human;
        releasePatch.SetResult();
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => pending);
        Assert.Equal(status, error.StatusCode);
        Assert.Contains("Wiki conflict", error.Message);
        Assert.Contains("page 42", error.Message);
        Assert.Contains("version 12", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(human, state);
        Assert.Equal(1, reads);
        Assert.Equal(1, patches);
    }

    [Theory]
    [InlineData("timeout", "matches the requested Markdown")]
    [InlineData("connection", "original Markdown")]
    [InlineData("malformed", "different Markdown")]
    [InlineData("server-error", "matches the requested Markdown")]
    [InlineData("redirect", "matches the requested Markdown")]
    [InlineData("no-content", "matches the requested Markdown")]
    [InlineData("wrong-project", "matches the requested Markdown")]
    [InlineData("wrong-id", "matches the requested Markdown")]
    [InlineData("wrong-slug", "matches the requested Markdown")]
    [InlineData("no-advance", "matches the requested Markdown")]
    [InlineData("version-jump", "matches the requested Markdown")]
    public async Task AmbiguousPatchReconcilesOriginalIdOnceAndRemainsUnverified(string failure, string observation)
    {
        var reads = 0;
        var after = failure switch
        {
            "connection" => WikiFixtures.Page(Original),
            "malformed" => WikiFixtures.Page("private concurrent content", version: 13),
            _ => WikiFixtures.Page(Edited, version: 13)
        };
        var handler = new FakeHttpMessageHandler()
            .AddRoute(HttpMethod.Get, PageRoute, _ => WikiFixtures.Json(++reads == 1 ? WikiFixtures.Page(Original) : after))
            .AddRoute(HttpMethod.Patch, PageRoute, _ => failure switch
            {
                "timeout" => throw new TaskCanceledException("private", new TimeoutException()),
                "connection" => throw new HttpRequestException("private"),
                "malformed" => WikiFixtures.Json("{private"),
                "server-error" => WikiFixtures.Json("private", HttpStatusCode.BadGateway),
                "redirect" => WikiFixtures.Json("private", HttpStatusCode.TemporaryRedirect),
                "no-content" => WikiFixtures.Json("", HttpStatusCode.NoContent),
                "wrong-project" => WikiFixtures.Json(WikiFixtures.Page(Edited, 13, project: 456)),
                "wrong-id" => WikiFixtures.Json(WikiFixtures.Page(Edited, 13, id: 44)),
                "wrong-slug" => WikiFixtures.Json(WikiFixtures.Page(Edited, 13, slug: "private")),
                "no-advance" => WikiFixtures.Json(WikiFixtures.Page(Edited, 12)),
                _ => WikiFixtures.Json(WikiFixtures.Page(Edited, 14))
            });
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Contains("unverified", error.Message);
        if (failure == "server-error") Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Contains(observation, error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get], handler.Requests.Skip(1).Select(r => r.Method));
    }

    [Theory]
    [InlineData("response-normalized")]
    [InlineData("read-normalized")]
    [InlineData("read-version")]
    [InlineData("read-forbidden")]
    [InlineData("read-failed")]
    [InlineData("read-other-id")]
    public async Task VerificationAfterSuccessfulPatchFailsClosedOnAnyMismatch(string failure)
    {
        var reads = 0;
        var normalized = Edited.Replace("\r\n", "\n", StringComparison.Ordinal);
        var handler = new FakeHttpMessageHandler()
            .AddRoute(HttpMethod.Get, PageRoute, _ => ++reads == 1 ? WikiFixtures.Json(WikiFixtures.Page(Original)) :
                failure switch
                {
                    "read-normalized" => WikiFixtures.Json(WikiFixtures.Page(normalized, 13)),
                    "read-version" => WikiFixtures.Json(WikiFixtures.Page(Edited, 14)),
                    "read-forbidden" => WikiFixtures.Json("private", HttpStatusCode.Forbidden),
                    "read-failed" => throw new IOException("private"),
                    "read-other-id" => WikiFixtures.Json(WikiFixtures.Page(Edited, 13, id: 45)),
                    _ => WikiFixtures.Json(WikiFixtures.Page(Edited, 13))
                })
            .AddJsonRoute(HttpMethod.Patch, PageRoute, WikiFixtures.Page(failure == "response-normalized" ? normalized : Edited, 13));
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Contains("may already have applied", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get], handler.Requests.Skip(1).Select(r => r.Method));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DefiniteRejectionsAreNotRetriedOrMisclassifiedAsVersionConflicts(HttpStatusCode status)
    {
        var handler = WikiFixtures.Get(WikiFixtures.Page(Original))
            .AddJsonRoute(HttpMethod.Patch, PageRoute, """{"content":["private"]}""", status);
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("Wiki conflict", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], handler.Requests.Skip(1).Select(r => r.Method));
    }

    [Fact]
    public async Task Received401ReplaysOriginalPatchOnlyOnceAndDoesNotRefreshThePageVersion()
    {
        var patches = 0;
        var handler = WikiFixtures.Get(WikiFixtures.Page(Original))
            .AddJsonRoute(HttpMethod.Post, "/api/v1/auth/refresh", """{"auth_token":"refreshed"}""")
            .AddRoute(HttpMethod.Patch, PageRoute, _ => ++patches == 1
                ? WikiFixtures.Json("{}", HttpStatusCode.Unauthorized)
                : WikiFixtures.Json("""{"version":["private"]}""", HttpStatusCode.BadRequest));
        using var fixture = TaigaTestClient.Create(handler);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() => WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Contains("Wiki conflict", error.Message);
        var requests = handler.Requests.Where(r => r.Uri.AbsolutePath == PageRoute).ToArray();
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch, HttpMethod.Patch], requests.Select(r => r.Method));
        Assert.Equal(requests[1].BodyBytes, requests[2].BodyBytes);
        Assert.Equal("Bearer refreshed", Assert.Single(requests[2].Headers["Authorization"]));
    }

    [Fact]
    public async Task EditingIsDisabledByDefaultWithoutAnyHttp()
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        var api = new WikiApi(fixture.Transport);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            api.UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Contains("disabled", error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task InvalidEditsFailBeforeAuthentication()
    {
        var handler = new FakeHttpMessageHandler();
        using var fixture = TaigaTestClient.Create(handler);
        var api = WikiFixtures.Editable(fixture.Transport);
        var hash = Hash(Original);
        await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(0, 42, 12, hash, Old, Replacement));
        await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, -1, 12, hash, Old, Replacement));
        await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, 42, -1, hash, Old, Replacement));
        foreach (var invalidHash in new[] { null, "", hash[1..], hash + "0", new string('X', 64) })
            await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, 42, 12, invalidHash!, Old, Replacement));
        foreach (var invalidText in new[] { null, "", " ", "\ud800" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, 42, 12, hash, invalidText!, Replacement));
            await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, 42, 12, hash, Old, invalidText!));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => api.UpdatePageAsync(123, 42, 12, hash, Old, Old));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task PatchSendsOnlyCompleteEditedMarkdownAndOriginalVersion()
    {
        var reads = 0;
        var handler = new FakeHttpMessageHandler()
            .AddRoute(HttpMethod.Get, PageRoute, _ => ++reads == 1
                ? WikiFixtures.Json(WikiFixtures.Page(Original))
                : WikiFixtures.Json(WikiFixtures.Page(Edited, version: 13)))
            .AddJsonRoute(HttpMethod.Patch, PageRoute, WikiFixtures.Page(Edited, version: 13));
        using var fixture = TaigaTestClient.Create(handler);
        var result = await WikiFixtures.Editable(fixture.Transport)
            .UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement);
        Assert.True(result.Verified);
        Assert.Equal("updated", result.Operation);
        Assert.Equal(123, result.Project);
        Assert.Equal(42, result.Id);
        Assert.Equal(13, result.Version);
        Assert.Equal("roadmap", result.Slug);
        Assert.Equal(Hash(Edited).ToLowerInvariant(), result.ContentHash);
        var requests = handler.Requests.Skip(1).ToArray();
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch, HttpMethod.Get], requests.Select(r => r.Method));
        Assert.All(requests, r => Assert.Equal(PageRoute, r.Uri.PathAndQuery));
        var body = JsonSerializer.Deserialize<JsonElement>(requests[1].Body);
        Assert.Equal(["content", "version"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(12, body.GetProperty("version").GetInt32());
        Assert.Equal(Edited, body.GetProperty("content").GetString());
        Assert.Contains(WikiFixtures.Observation, body.GetProperty("content").GetString());
    }

    [Theory]
    [InlineData("version")]
    [InlineData("fingerprint")]
    [InlineData("id")]
    [InlineData("project")]
    [InlineData("earlier-version")]
    public async Task ConflictsBeforePatchLeaveInterveningEditsUntouched(string reason)
    {
        var humanEdit = Original.Replace("Observation cannot", "Observing must never", StringComparison.Ordinal);
        var page = reason switch
        {
            "version" => WikiFixtures.Page(humanEdit, version: 13),
            "fingerprint" => WikiFixtures.Page(humanEdit),
            "id" => WikiFixtures.Page(Original, id: 43),
            "project" => WikiFixtures.Page(Original, project: 124),
            _ => WikiFixtures.Page(Original, version: 11)
        };
        var handler = WikiFixtures.Get(page);
        using var fixture = TaigaTestClient.Create(handler);
        var api = WikiFixtures.Editable(fixture.Transport);
        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            api.UpdatePageAsync(123, 42, 12, Hash(Original), Old, Replacement));
        Assert.Contains("conflict", error.Message);
        Assert.DoesNotContain("Observing", error.Message);
        Assert.DoesNotContain(Replacement, error.Message);
        if (reason == "version") Assert.Contains("13", error.Message);
        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Requests.Skip(1)).Method);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("## ")]
    [InlineData(null)]
    public async Task MissingAmbiguousAndWholePageTargetsNeverReachPatch(string? target)
    {
        var handler = WikiFixtures.Get(WikiFixtures.Page(Original));
        using var fixture = TaigaTestClient.Create(handler);
        var api = WikiFixtures.Editable(fixture.Transport);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            api.UpdatePageAsync(123, 42, 12, Hash(Original), target ?? Original, Replacement));
        Assert.Equal(HttpMethod.Get, Assert.Single(handler.Requests.Skip(1)).Method);
    }
}
