using System.Net;
using System.Text;
using System.Text.Json;
using TaigaMCP.Api;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class UserStoryUpdateTests
{
    [Theory]
    [InlineData("omitted")]
    [InlineData("set")]
    [InlineData("clear")]
    public async Task UpdateUserStoryAsync_UsesPresenceAwareAssignmentPayload(string assignmentCase)
    {
        var handler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var story = assignmentCase switch
            {
                "omitted" => await api.UpdateUserStoryAsync(102, version: 7, description: "Changed"),
                "set" => await api.UpdateUserStoryAsync(102, version: 7, description: "Changed", assigned_to: 42),
                "clear" => await api.UpdateUserStoryAsync(102, version: 7, description: "Changed", clearFields: ["assigned_to"]),
                _ => throw new InvalidOperationException()
            };

            Assert.Equal(8, story.Version);
            Assert.Equal("Server subject", story.Subject);
            Assert.Equal(23, story.Points![7]);
            Assert.Equal(5.5, story.TotalPoints);
            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            var root = body.RootElement;
            AssertPatchProperties(
                root,
                assignmentCase == "omitted"
                    ? ["description", "version"]
                    : ["assigned_to", "description", "version"]);
            Assert.Equal(7, root.GetProperty("version").GetInt32());
            Assert.Equal("Changed", root.GetProperty("description").GetString());

            if (assignmentCase == "omitted")
                Assert.False(root.TryGetProperty("assigned_to", out _));
            else if (assignmentCase == "set")
                Assert.Equal(42, root.GetProperty("assigned_to").GetInt32());
            else
                Assert.Equal(JsonValueKind.Null, root.GetProperty("assigned_to").ValueKind);
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_UnassignsWithoutChangingSprint()
    {
        var handler = CreateUpdateHandler();
        using var fixture = TaigaTestClient.Create(handler);
        await new UserStoryApi(fixture.Transport).UpdateUserStoryAsync(102, 7, clearFields: ["assigned_to"]);

        var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        using var body = JsonDocument.Parse(patch.Body);
        AssertPatchProperties(body.RootElement, ["assigned_to", "version"]);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("assigned_to").ValueKind);
        Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task UpdateUserStoryAsync_MapsMilestoneAndSupportsExplicitSprintRemoval()
    {
        var setHandler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(setHandler))
        {
            var api = new UserStoryApi(fixture.Transport);
            await api.UpdateUserStoryAsync(102, version: 7, milestoneId: 55);

            var setPatch = Assert.Single(setHandler.Requests, request => request.Method == HttpMethod.Patch);
            using var setBody = JsonDocument.Parse(setPatch.Body);
            AssertPatchProperties(setBody.RootElement, ["milestone", "version"]);
            Assert.Equal(55, setBody.RootElement.GetProperty("milestone").GetInt32());
            Assert.Equal(7, setBody.RootElement.GetProperty("version").GetInt32());
        }

        var clearHandler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(clearHandler))
        {
            var api = new UserStoryApi(fixture.Transport);
            await api.UpdateUserStoryAsync(102, version: 7, clearFields: ["milestone"]);

            var clearPatch = Assert.Single(clearHandler.Requests, request => request.Method == HttpMethod.Patch);
            using var clearBody = JsonDocument.Parse(clearPatch.Body);
            AssertPatchProperties(clearBody.RootElement, ["milestone", "version"]);
            Assert.Equal(JsonValueKind.Null, clearBody.RootElement.GetProperty("milestone").ValueKind);
            Assert.Equal(7, clearBody.RootElement.GetProperty("version").GetInt32());
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_SendsExplicitEmptyDescriptionAndTags()
    {
        var handler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);
            await api.UpdateUserStoryAsync(102, version: 7, description: "", tags: []);

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            AssertPatchProperties(body.RootElement, ["description", "tags", "version"]);
            Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(string.Empty, body.RootElement.GetProperty("description").GetString());
            Assert.Empty(body.RootElement.GetProperty("tags").EnumerateArray());
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_AllowsCommentOnlyUpdateWithoutOtherFields()
    {
        var handler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);
            await api.UpdateUserStoryAsync(102, version: 7, comment: "Returned to backlog.");

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            AssertPatchProperties(body.RootElement, ["comment", "version"]);
            Assert.Equal("Returned to backlog.", body.RootElement.GetProperty("comment").GetString());
            Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_DuplicateClearsRemainExplicitAtVersionZero()
    {
        var handler = CreateUpdateHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);
            await api.UpdateUserStoryAsync(102, 0, description: "", tags: [],
                clearFields: ["assigned_to", "assigned_to", "milestone", "milestone"]);

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            var expected = JsonSerializer.Deserialize<JsonElement>(
                """{"version":0,"description":"","tags":[],"assigned_to":null,"milestone":null}""");
            Assert.True(JsonElement.DeepEquals(expected, body.RootElement));
        }
    }

    [Theory]
    [InlineData("id")]
    [InlineData("version")]
    [InlineData("status")]
    [InlineData("assigned")]
    [InlineData("milestone")]
    [InlineData("subject")]
    [InlineData("no-change")]
    [InlineData("wrong-case")]
    [InlineData("milestone-conflict")]
    [InlineData("milestone-case")]
    [InlineData("blank-comment")]
    [InlineData("unsupported-clear")]
    [InlineData("conflicting-clear")]
    public async Task UpdateUserStoryAsync_RejectsInvalidInputsBeforeHttp(string scenario)
    {
        var handler = new FakeHttpMessageHandler();
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            await Assert.ThrowsAsync<ArgumentException>(() => scenario switch
            {
                "id" => api.UpdateUserStoryAsync(0, version: 7, description: "Changed"),
                "version" => api.UpdateUserStoryAsync(102, version: -1, description: "Changed"),
                "status" => api.UpdateUserStoryAsync(102, version: 7, status: 0),
                "assigned" => api.UpdateUserStoryAsync(102, version: 7, assigned_to: 0),
                "milestone" => api.UpdateUserStoryAsync(102, version: 7, milestoneId: 0),
                "subject" => api.UpdateUserStoryAsync(102, version: 7, subject: "  "),
                "no-change" => api.UpdateUserStoryAsync(102, version: 7),
                "wrong-case" => api.UpdateUserStoryAsync(102, 0, clearFields: ["Assigned_To"]),
                "milestone-conflict" => api.UpdateUserStoryAsync(102, 0, milestoneId: 1, clearFields: ["milestone"]),
                "milestone-case" => api.UpdateUserStoryAsync(102, 0, clearFields: ["Milestone"]),
                "blank-comment" => api.UpdateUserStoryAsync(102, 0, comment: "  "),
                "unsupported-clear" => api.UpdateUserStoryAsync(102, version: 7, clearFields: ["description"]),
                "conflicting-clear" => api.UpdateUserStoryAsync(102, version: 7, assigned_to: 42, clearFields: ["assigned_to"]),
                _ => throw new InvalidOperationException()
            });

            Assert.Empty(handler.Requests);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"version\":[\"invalid synthetic-token\"]}", "400", "version")]
    [InlineData(HttpStatusCode.Conflict, "{\"detail\":\"Version conflict synthetic-token\"}", "409", "version")]
    public async Task UpdateUserStoryAsync_PropagatesSafeHttpStatusWithoutRetry(
        HttpStatusCode statusCode,
        string errorBody,
        string expectedStatus,
        string expectedDetail)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Patch, "/api/v1/userstories/102", errorBody, statusCode);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateUserStoryAsync(102, version: 7, status: 1));

            Assert.Contains(expectedStatus, exception.Message);
            Assert.Contains(expectedDetail, exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic-token", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Get);
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_AllowsServerAcceptedStaleVersionWithoutReplay()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/userstories/102",
                """
                {"id":102,"ref":18,"project":12,"subject":"Server accepted non-overlapping edit","status":7,"status_extra_info":{"name":"Ready"},"assigned_to":42,"tags":[],"milestone":55,"version":8}
                """);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var story = await api.UpdateUserStoryAsync(102, version: 7, status: 7);

            Assert.Equal(8, story.Version);
            Assert.Equal("Server accepted non-overlapping edit", story.Subject);
            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Get);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "permission denied")]
    [InlineData(HttpStatusCode.NotFound, "resource not found")]
    public async Task UpdateUserStoryAsync_PropagatesForbiddenOrMissingWithoutRetry(
        HttpStatusCode statusCode,
        string category)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/userstories/102",
                "{\"detail\":\"secret synthetic-token\"}",
                statusCode);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateUserStoryAsync(102, version: 7, status: 1));

            Assert.Contains(((int)statusCode).ToString(), exception.Message);
            Assert.Contains(category, exception.Message);
            Assert.DoesNotContain("synthetic-token", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Get);
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_ReadModifyReadUsesServerVersionAndPreservesUnrelatedFields()
    {
        var readBack = """
            {"id":102,"ref":18,"project":12,"subject":"Before","description":"Keep this","status":1,"status_extra_info":{"name":"Backlog"},"assigned_to":11,"tags":[["keep","#336699"]],"milestone":55,"version":4}
            """;
        string patchBody = string.Empty;
        var handler = new FakeHttpMessageHandler()
            .AddRoute(
                HttpMethod.Patch,
                "/api/v1/userstories/102",
                request =>
                {
                    patchBody = request.Body;
                    readBack = """
                        {"id":102,"ref":18,"project":12,"subject":"After","description":"Keep this","status":7,"status_extra_info":{"name":"Ready"},"assigned_to":42,"tags":[["keep","#336699"]],"milestone":55,"version":5}
                        """;
                    return JsonResponse(readBack);
                })
            .AddRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                _ => JsonResponse(readBack));
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var before = await api.GetUserStoryAsync(102);
            var updated = await api.UpdateUserStoryAsync(102, before.Version, status: 7, assigned_to: 42);
            var after = await api.GetUserStoryAsync(102);

            Assert.Equal(4, before.Version);
            Assert.Equal(5, updated.Version);
            Assert.Equal("After", updated.Subject);
            Assert.Equal(5, after.Version);
            Assert.Equal("After", after.Subject);
            using var body = JsonDocument.Parse(patchBody);
            AssertPatchProperties(body.RootElement, "assigned_to", "status", "version");
            Assert.Equal(4, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(7, body.RootElement.GetProperty("status").GetInt32());
            Assert.Equal(42, body.RootElement.GetProperty("assigned_to").GetInt32());
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_ReportsMalformedSuccessWithoutRetry()
    {
        var handler = new FakeHttpMessageHandler()
            .AddTextRoute(HttpMethod.Patch, "/api/v1/userstories/102", "not json");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new UserStoryApi(fixture.Transport);

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateUserStoryAsync(102, version: 7, status: 1));

            Assert.Contains("may already have applied", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        }
    }

    [Fact]
    public async Task UpdateUserStoryAsync_ReportsMalformedEstimateAsPotentiallyAppliedWithSafeDetail()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/userstories/102",
                """{"id":102,"version":8,"points":{"bad":23}}""");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new UserStoryApi(fixture.Transport)
                    .UpdateUserStoryAsync(102, version: 7, status: 1));

            Assert.Contains("may already have applied", exception.Message);
            Assert.Contains("role id", exception.Message);
            Assert.DoesNotContain("bad", exception.Message);
        }
    }

    private static FakeHttpMessageHandler CreateUpdateHandler()
        => new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/userstories/102",
                """
                {"id":102,"ref":18,"project":12,"subject":"Server subject","description":"Server description","status":7,"status_extra_info":{"name":"Ready"},"assigned_to":42,"tags":[["search","#336699"]],"milestone":55,"points":{"7":23},"total_points":5.5,"modified_date":"2026-09-28T12:30:00Z","version":8}
                """);

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static void AssertPatchProperties(JsonElement body, params string[] expectedNames)
    {
        var actualNames = body.EnumerateObject().Select(property => property.Name);
        Assert.Equal(
            expectedNames.OrderBy(name => name, StringComparer.Ordinal),
            actualNames.OrderBy(name => name, StringComparer.Ordinal));
    }
}
