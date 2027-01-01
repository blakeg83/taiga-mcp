using System.Net;
using System.Text.Json;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

internal static class EpicStoryLinkFixtures
{
    public const string Success = """
        {"epic":301,"user_story":102,"order":9001}
        """;

    public const string Duplicate = """
        {"non_field_errors":["The fields epic, user_story must make a unique set."]}
        """;

    public const string DjangoDuplicate = """
        {"__all__":["Related user story with this User story and Epic already exists."]}
        """;

    public const string MissingLink = """
        {"detail":"Not found."}
        """;

    public const string PermissionDenied = """
        {"detail":"Permission denied."}
        """;

    public static JsonElement Parse(string json)
        => JsonDocument.Parse(json).RootElement.Clone();
}

public sealed class EpicStoryLinkFixtureTests
{
    [Fact]
    public void SuccessResponseUsesNestedLookupIdentifiersAndRelationshipOrder()
    {
        var response = EpicStoryLinkFixtures.Parse(EpicStoryLinkFixtures.Success);

        Assert.Equal(301, response.GetProperty("epic").GetInt32());
        Assert.Equal(102, response.GetProperty("user_story").GetInt32());
        Assert.Equal(9001, response.GetProperty("order").GetInt64());
    }

    [Fact]
    public void DuplicateResponseIsAValidationFailureRatherThanAnUnqualifiedNotFound()
    {
        var response = EpicStoryLinkFixtures.Parse(EpicStoryLinkFixtures.Duplicate);

        Assert.Equal(JsonValueKind.Array, response.GetProperty("non_field_errors").ValueKind);
        Assert.Contains("unique", response.GetProperty("non_field_errors")[0].GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(EpicStoryLinkFixtures.MissingLink, HttpStatusCode.NotFound)]
    [InlineData(EpicStoryLinkFixtures.PermissionDenied, HttpStatusCode.Forbidden)]
    public void MissingAndPermissionFixturesRetainTheirDistinctHttpSemantics(string body, HttpStatusCode statusCode)
    {
        using var document = JsonDocument.Parse(body);

        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.True((int)statusCode is 403 or 404);
        Assert.True(document.RootElement.TryGetProperty("detail", out _));
    }
}

public sealed class EpicStoryLinkApiTests
{
    [Fact]
    public async Task LinkUserStoryToEpicAsync_ConfirmsResourcesAndPostsRelationshipWithOrder()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                EpicStoryLinkFixtures.Success,
                HttpStatusCode.Created);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var link = await new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102, order: 9001);

            Assert.Equal(301, link.EpicId);
            Assert.Equal(102, link.UserStoryId);
            Assert.Equal(9001, link.Order);
            Assert.True(link.Created);

            var post = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
            using var body = JsonDocument.Parse(post.Body);
            Assert.Equal(
                new[] { "epic", "order", "user_story" },
                body.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Equal(301, body.RootElement.GetProperty("epic").GetInt32());
            Assert.Equal(102, body.RootElement.GetProperty("user_story").GetInt32());
            Assert.Equal(9001, body.RootElement.GetProperty("order").GetInt64());
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Patch);
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_ExistingRelationshipKeepsServerOrderAndSkipsWrites()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                "{\"epic\":301,\"user_story\":102,\"order\":1234}");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var link = await new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102, order: 9001);

            AssertRequests(handler, 2);
            Assert.Equal(1234, link.Order);
            Assert.False(link.Created);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Get &&
                request.Uri.AbsolutePath.EndsWith("related_userstories/102", StringComparison.Ordinal));
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_OmitsOrderWhenNotRequested()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                EpicStoryLinkFixtures.Success,
                HttpStatusCode.Created);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            await new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102);

            using var body = JsonDocument.Parse(Assert.Single(
                handler.Requests,
                request => request.Method == HttpMethod.Post &&
                    request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal)).Body);
            Assert.False(body.RootElement.TryGetProperty("order", out _));
        }
    }

    private static readonly string[] LinkRequests =
    [
        "POST /api/v1/auth",
        "GET /api/v1/epics/301/related_userstories/102",
        "GET /api/v1/epics/301",
        "GET /api/v1/userstories/102",
        "POST /api/v1/epics/301/related_userstories",
        "GET /api/v1/epics/301/related_userstories/102"
    ];

    private static void AssertRequests(FakeHttpMessageHandler handler, int count)
        => Assert.Equal(LinkRequests.Take(count), handler.Requests.Select(r => $"{r.Method} {r.Uri.PathAndQuery}"));

    [Theory]
    [InlineData(999, 102, false)]
    [InlineData(301, 103, false)]
    [InlineData(999, 102, true)]
    [InlineData(301, 103, true)]
    public async Task RejectMismatchedRelationshipRead(int epicId, int storyId, bool afterDuplicate)
    {
        var body = JsonSerializer.Serialize(new { epic = epicId, user_story = storyId, order = 1, extra = "secret" });
        var handler = afterDuplicate
            ? LinkPostErrorRoutes(EpicStoryLinkFixtures.Duplicate, body)
            : new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, "/api/v1/epics/301/related_userstories/102", body);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));
            Assert.Contains("unexpected epic/user story relationship", error.Message);
            Assert.DoesNotContain("secret", error.Message);
            AssertRequests(handler, afterDuplicate ? 6 : 2);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, EpicStoryLinkFixtures.Duplicate, "permission denied")]
    [InlineData(HttpStatusCode.Forbidden, EpicStoryLinkFixtures.DjangoDuplicate, "permission denied")]
    [InlineData(HttpStatusCode.BadRequest, """{"non_field_errors":["Order must be unique"]}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"user_story":["This story is already linked to a different epic."]}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"__all__":["This project is already related to a different portfolio."]}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"epic":"An epic with this user_story order already exists."}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"non_field_errors":["The order must be unique among user_story entries in this epic."]}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"non_field_errors":["The fields epic, user_story must make a unique set."],"order":["Invalid order."]}""", "validation failed")]
    [InlineData(HttpStatusCode.BadRequest, """{"non_field_errors":["The fields epic, user_story must make a unique set.","Invalid order."]}""", "validation failed")]
    public async Task DoNotReconcileUnrelatedErrors(HttpStatusCode status, string body, string category)
    {
        // A second GET would find the requested pair and hide the original failure.
        var handler = LinkPostErrorRoutes(body, EpicStoryLinkFixtures.Success, status);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));
            Assert.Equal(status, error.StatusCode);
            Assert.Contains(category, error.Message);
            Assert.DoesNotContain("unique", error.Message);
            Assert.DoesNotContain("already", error.Message);
            Assert.DoesNotContain("Invalid order", error.Message);
            AssertRequests(handler, 5);
        }
    }

    private static FakeHttpMessageHandler LinkPostErrorRoutes(
        string errorBody,
        string receipt,
        HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var nestedReads = 0;
        return new FakeHttpMessageHandler()
            .AddRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                _ =>
                {
                    nestedReads++;
                    return nestedReads == 1
                        ? Response(HttpStatusCode.NotFound, EpicStoryLinkFixtures.MissingLink)
                        : Response(HttpStatusCode.OK, receipt);
                })
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/301", EpicDetailFixtures.Rich)
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                "{\"id\":102,\"ref\":18,\"project\":123,\"status\":7,\"status_extra_info\":{\"name\":\"Ready\"},\"version\":4}")
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                errorBody,
                status);
    }

    [Theory]
    [InlineData(EpicStoryLinkFixtures.Duplicate)]
    [InlineData(EpicStoryLinkFixtures.DjangoDuplicate)]
    [InlineData("""{"non_field_errors":"The fields user_story, epic must make a unique set."}""")]
    [InlineData("""{"__all__":["Related user story with this Epic and User story already exists."]}""")]
    public async Task LinkUserStoryToEpicAsync_RecognizedConcurrentDuplicateReadsBackConfirmedLink(string errorBody)
    {
        var handler = LinkPostErrorRoutes(errorBody, EpicStoryLinkFixtures.Success);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var link = await new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102, order: 17);

            Assert.Equal(301, link.EpicId);
            Assert.Equal(102, link.UserStoryId);
            Assert.Equal(9001, link.Order);
            Assert.False(link.Created);
            AssertRequests(handler, 6);
            Assert.Equal(2, handler.Requests.Count(request => request.Method == HttpMethod.Get &&
                request.Uri.AbsolutePath.EndsWith("related_userstories/102", StringComparison.Ordinal)));
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_UnconfirmedDuplicatePreservesValidationError()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(HttpMethod.Post, "/api/v1/epics/301/related_userstories",
                EpicStoryLinkFixtures.DjangoDuplicate, HttpStatusCode.BadRequest);
        using var fixture = TaigaTestClient.Create(handler);

        var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("Taiga HTTP 400: validation failed.", error.Message);
        AssertRequests(handler, 6);
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_DoesNotTreatUnrelatedBadRequestAsDuplicate()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                "{\"user_story\":[\"The story is not accessible\"]}",
                HttpStatusCode.BadRequest);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

            Assert.Contains("400", exception.Message);
            Assert.Contains("user_story: rejected", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
            Assert.Equal(1, handler.Requests.Count(request => request.Uri.AbsolutePath.EndsWith("related_userstories/102", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_AllowsTaigaToDecideCrossProjectEligibility()
    {
        var handler = MissingLinkThenResourceRoutes(
            "{\"id\":102,\"ref\":18,\"project\":999,\"status\":7,\"status_extra_info\":{\"name\":\"Ready\"},\"version\":4}")
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                EpicStoryLinkFixtures.Success,
                HttpStatusCode.Created);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var link = await new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102);

            Assert.True(link.Created);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_DoesNotPostWhenNested404BelongsToMissingStory()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                EpicStoryLinkFixtures.MissingLink,
                HttpStatusCode.NotFound)
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/301", EpicDetailFixtures.Rich)
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                "{\"detail\":\"missing story\"}",
                HttpStatusCode.NotFound);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

            Assert.Contains("404", exception.Message);
            AssertRequests(handler, 4);
            Assert.Contains("resource not found", exception.Message);
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_DoesNotRetryAmbiguousPostTransportFailure()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddExceptionRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                new IOException("secret transport details"));
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

            Assert.Contains("may already have applied", exception.Message);
            Assert.DoesNotContain("secret transport details", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Get &&
                request.Uri.AbsolutePath.EndsWith("related_userstories/102", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("{\"epic\":301,\"user_story\":102}")]
    [InlineData("{\"epic\":301,\"user_story\":102,\"order\":\"later\"}")]
    [InlineData("""{"epic":999,"user_story":102,"order":1}""")]
    [InlineData("""{"epic":301,"user_story":103,"order":1}""")]
    public async Task LinkUserStoryToEpicAsync_ReportsMalformedSuccessfulResponseAsPotentiallyApplied(string responseBody)
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                responseBody,
                HttpStatusCode.Created);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

            Assert.Contains("may already have applied", exception.Message);
            Assert.Contains("response mapping failed", exception.Message);
            AssertRequests(handler, 5);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicAsync_DoesNotPostWhenNested404BelongsToInaccessibleEpic()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                EpicStoryLinkFixtures.MissingLink,
                HttpStatusCode.NotFound)
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301",
                EpicStoryLinkFixtures.PermissionDenied,
                HttpStatusCode.Forbidden);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(301, 102));

            Assert.Contains("403", exception.Message);
            AssertRequests(handler, 3);
            Assert.Contains("permission denied", exception.Message);
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post &&
                request.Uri.AbsolutePath.EndsWith("/related_userstories", StringComparison.Ordinal));
            Assert.DoesNotContain(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/userstories/102"));
        }
    }

    [Theory]
    [InlineData(0, 102)]
    [InlineData(301, 0)]
    public async Task LinkUserStoryToEpicAsync_RejectsNonpositiveIdsBeforeHttp(int epicId, int userStoryId)
    {
        var handler = new FakeHttpMessageHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                new EpicApi(fixture.Transport).LinkUserStoryToEpicAsync(epicId, userStoryId));

            Assert.Empty(handler.Requests);
        }
    }

    private static FakeHttpMessageHandler MissingLinkThenResourceRoutes(string? storyJson = null)
        => new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                EpicStoryLinkFixtures.MissingLink,
                HttpStatusCode.NotFound)
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/301", EpicDetailFixtures.Rich)
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                storyJson ?? "{\"id\":102,\"ref\":18,\"project\":123,\"status\":7,\"status_extra_info\":{\"name\":\"Ready\"},\"version\":4}");

    private static HttpResponseMessage Response(HttpStatusCode statusCode, string body)
        => new(statusCode)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
}

public sealed class EpicStoryLinkToolTests
{
    [Fact]
    public async Task LinkUserStoryToEpicTool_ReturnsPublicRelationshipShape()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                "{\"epic\":301,\"user_story\":102,\"order\":1234}");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var json = JsonSerializer.Deserialize<JsonElement>(await new EpicTools(new EpicApi(fixture.Transport)).LinkUserStoryToEpic(301, 102, 9001));

            Assert.Equal(301, json.GetProperty("epic_id").GetInt32());
            Assert.Equal(102, json.GetProperty("user_story_id").GetInt32());
            Assert.Equal(1234, json.GetProperty("order").GetInt64());
            Assert.False(json.GetProperty("created").GetBoolean());
        }
    }

    [Fact]
    public async Task LinkUserStoryToEpicTool_ReportsMalformedSuccessfulResponseAsPotentiallyApplied()
    {
        var handler = MissingLinkThenResourceRoutes()
            .AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/epics/301/related_userstories",
                "{\"epic\":301,\"user_story\":102,\"order\":null}",
                HttpStatusCode.Created);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
                new EpicTools(new EpicApi(fixture.Transport)).LinkUserStoryToEpic(301, 102));

            Assert.Contains("may already have applied", exception.Message);
            Assert.DoesNotContain("order", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static FakeHttpMessageHandler MissingLinkThenResourceRoutes()
        => new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/301/related_userstories/102",
                EpicStoryLinkFixtures.MissingLink,
                HttpStatusCode.NotFound)
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/301", EpicDetailFixtures.Rich)
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                "{\"id\":102,\"ref\":18,\"project\":123,\"status\":7,\"status_extra_info\":{\"name\":\"Ready\"},\"version\":4}");
}
