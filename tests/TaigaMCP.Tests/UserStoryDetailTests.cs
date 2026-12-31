using System.Net;
using System.Text.Json;
using ModelContextProtocol;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class UserStoryDetailTests
{
    public static IEnumerable<object[]> EnrichmentCases()
    {
        foreach (var operation in new[] { "detail", "create", "update", "estimate" })
        foreach (var scenario in new[] { "inline", "fallback", "unavailable", "no-project", "failure", "cancel" })
            yield return [operation, scenario];
    }

    [Theory]
    [MemberData(nameof(EnrichmentCases))]
    public async Task EnrichmentPreservesStoryAndNeverRepeatsOperation(string operation, string scenario)
    {
        var method = operation switch
        {
            "detail" => HttpMethod.Get,
            "create" => HttpMethod.Post,
            _ => HttpMethod.Patch
        };
        var path = operation == "create" ? "/api/v1/userstories" : "/api/v1/userstories/102";
        var body = JsonSerializer.Serialize(new
        {
            id = 102,
            project = scenario == "no-project" ? (int?)null : 123,
            status = 7,
            status_extra_info = scenario == "inline" ? new { name = "Inline" } : null,
            version = 8,
            points = new Dictionary<string, int> { ["7"] = 21 },
            total_points = 5
        });
        using var cancellation = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler().AddJsonRoute(method, path, body);
        const string statuses = "/api/v1/userstory-statuses";
        if (scenario == "cancel")
            handler.AddRoute(HttpMethod.Get, statuses, _ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });
        else if (scenario == "failure")
            handler.AddJsonRoute(HttpMethod.Get, statuses, """{"detail":"secret"}""", HttpStatusCode.Forbidden);
        else
            handler.AddJsonRoute(HttpMethod.Get, statuses, scenario == "unavailable" ? "[]" : """[{"id":7,"name":"Loaded"}]""");

        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));
            var token = cancellation.Token;
            Task<Models.UserStoryDetailDto> RunAsync() => operation switch
            {
                "detail" => api.GetUserStoryAsync(102, token),
                "create" => api.CreateUserStoryAsync(123, "Story", cancellationToken: token),
                "update" => api.UpdateUserStoryAsync(102, 7, subject: "Story", cancellationToken: token),
                "estimate" => api.SetUserStoryEstimatesAsync(102, 7, [new() { RoleId = 7, PointId = 21 }], token),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };

            if (scenario is "failure" or "cancel")
            {
                Exception error = scenario == "cancel"
                    ? await Assert.ThrowsAnyAsync<OperationCanceledException>(RunAsync)
                    : await Assert.ThrowsAsync<TaigaRequestException>(RunAsync);
                Assert.Equal(operation != "detail", error.Message.Contains("may already have applied"));
                Assert.DoesNotContain("secret", error.Message);
                if (error is OperationCanceledException cancelled)
                    Assert.Equal(token, cancelled.CancellationToken);
                else
                    Assert.Contains("403", error.Message);
            }
            else
            {
                var story = await RunAsync();
                Assert.Equal(7, story.StatusId);
                Assert.Equal(scenario switch { "inline" => "Inline", "fallback" => "Loaded", _ => null }, story.Status);
                Assert.Equal(21, story.Points![7]);
                Assert.Equal(5, story.TotalPoints);
            }

            var expected = new List<string> { "POST /api/v1/auth", $"{method} {path}" };
            if (scenario is not ("inline" or "no-project"))
                expected.Add($"GET {statuses}?project=123");
            Assert.Equal(expected, handler.Requests.Select(r => $"{r.Method} {r.Uri.PathAndQuery}"));
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_MapsDetailFieldsAndRelationshipsWithoutExtraReads()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """
                {
                  "id":102,
                  "ref":18,
                  "project":12,
                  "subject":"Allow saved searches",
                  "description":"**Acceptance:** preserve Markdown and Unicode — ✓",
                  "status":7,
                  "status_extra_info":{"name":"Ready","color":"#00aa00"},
                  "assigned_to":null,
                  "tags":[["search","#336699"],["backend",null]],
                  "milestone":null,
                  "modified_date":"2026-09-28T12:00:00Z",
                  "version":4,
                  "origin_issue":{"id":201,"ref":9,"subject":"Saved search"},
                  "origin_task":null,
                  "epics":[{"id":301,"ref":2,"subject":"Search","project":{"id":12},"new_field":"kept upstream"}],
                  "future_field":"ignored"
                }
                """);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var story = await api.GetUserStoryAsync(102);

            Assert.Equal(102, story.Id);
            Assert.Equal(18, story.Ref);
            Assert.Equal(12, story.Project);
            Assert.Equal("Allow saved searches", story.Subject);
            Assert.Equal("**Acceptance:** preserve Markdown and Unicode — ✓", story.Description);
            Assert.Equal(7, story.StatusId);
            Assert.Equal("Ready", story.Status);
            Assert.Null(story.AssignedTo);
            Assert.Equal(2, story.Tags!.Count);
            Assert.Equal("search", story.Tags[0][0].GetString());
            Assert.Equal("#336699", story.Tags[0][1].GetString());
            Assert.Null(story.Milestone);
            Assert.Equal("2026-09-28T12:00:00Z", story.Modified);
            Assert.Equal(4, story.Version);
            Assert.Equal(201, story.OriginIssue!.Value.GetProperty("id").GetInt32());
            Assert.Equal(1, story.Epics!.Value.GetArrayLength());
            Assert.Equal("kept upstream", story.Epics.Value[0].GetProperty("new_field").GetString());
            Assert.DoesNotContain(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/userstory-statuses"));
            Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/userstories/102"));
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_MapsSingleAndMultipleNativeRoleEstimates()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """
                {
                  "id":102,
                  "project":12,
                  "status":7,
                  "status_extra_info":{"name":"Ready"},
                  "points":{"7":23,"8":24},
                  "total_points":5.5,
                  "version":4
                }
                """);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var story = await new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth))
                .GetUserStoryAsync(102);

            Assert.NotNull(story.Points);
            Assert.Equal(2, story.Points!.Count);
            Assert.Equal(23, story.Points[7]);
            Assert.Equal(24, story.Points[8]);
            Assert.Equal(5.5, story.TotalPoints);
        }
    }

    [Fact]
    public async Task GetUserStoryTool_SerializesNativeEstimateFields()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """{"id":102,"project":12,"status":7,"status_extra_info":{"name":"Ready"},"points":{"7":23},"total_points":0.5,"version":4}""");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var tools = new UserStoryTools(new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

            using var json = JsonDocument.Parse(await tools.GetUserStory(102));
            var story = json.RootElement;
            Assert.Equal(23, story.GetProperty("points").GetProperty("7").GetInt32());
            Assert.Equal(0.5, story.GetProperty("total_points").GetDouble());
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_DistinguishesUnestimatedAndZeroPointTotals()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """{"id":102,"project":12,"status":7,"status_extra_info":{"name":"Ready"},"points":{"7":21},"total_points":null,"version":1}""")
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/103",
                """{"id":103,"project":12,"status":7,"status_extra_info":{"name":"Ready"},"points":{"7":22},"total_points":0,"version":1}""");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var unestimated = await api.GetUserStoryAsync(102);
            var zeroPoint = await api.GetUserStoryAsync(103);

            Assert.Null(unestimated.TotalPoints);
            Assert.Equal(0, zeroPoint.TotalPoints);
            Assert.Equal(21, unestimated.Points![7]);
            Assert.Equal(22, zeroPoint.Points![7]);
        }
    }

    [Theory]
    [InlineData("{\"7\":23,\"7\":24}")]
    [InlineData("{\"7\":23,\"07\":24}")]
    public async Task GetUserStoryAsync_RejectsDuplicateOrCollidingNativeRoleIds(string pointsJson)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                $"{{\"id\":102,\"version\":1,\"points\":{pointsJson}}}");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth)).GetUserStoryAsync(102));

            Assert.Contains("duplicate role id", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("23", exception.Message);
            Assert.DoesNotContain("24", exception.Message);
        }
    }

    [Theory]
    [InlineData("{\"points\":[]}", "points data")]
    [InlineData("{\"points\":{\"bad\":21}}", "role id")]
    [InlineData("{\"points\":{\"7\":\"21\"}}", "point id")]
    [InlineData("{\"total_points\":\"5\"}", "total_points")]
    public async Task GetUserStoryAsync_RejectsMalformedNativeEstimateData(string estimateJson, string expectedMessage)
    {
        var estimate = JsonDocument.Parse(estimateJson).RootElement.EnumerateObject().Single();
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                $"{{\"id\":102,\"version\":1,\"{estimate.Name}\":{estimate.Value.GetRawText()}}}");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth)).GetUserStoryAsync(102));

            Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_UsesProjectStatusLookupWhenExtraInfoIsAbsent()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """{"id":102,"project":12,"status":7,"version":3}""")
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstory-statuses",
                """[{"id":7,"name":"Ready"}]""");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var story = await api.GetUserStoryAsync(102);

            Assert.Equal(7, story.StatusId);
            Assert.Equal("Ready", story.Status);
            var statusRequest = Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/userstory-statuses"));
            Assert.Equal("?project=12", statusRequest.Uri.Query);
        }
    }

    [Fact]
    public async Task GetUserStoryTool_OmitsNullsButPreservesEmptyTags()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """{"id":102,"ref":18,"project":12,"subject":"Backlog","description":"","status":null,"assigned_to":null,"tags":[],"milestone":null,"version":0,"origin_issue":null,"origin_task":null,"epics":null}""");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var storyDto = await api.GetUserStoryAsync(102);
            using var json = JsonDocument.Parse(ToolResponseJson.Serialize(storyDto));
            var story = json.RootElement;
            Assert.Equal(0, story.GetProperty("version").GetInt32());
            Assert.Equal(JsonValueKind.Array, story.GetProperty("tags").ValueKind);
            Assert.False(story.TryGetProperty("assigned_to", out _));
            Assert.False(story.TryGetProperty("milestone", out _));
            Assert.False(story.TryGetProperty("origin_issue", out _));
            Assert.False(story.TryGetProperty("epics", out _));
            Assert.False(story.TryGetProperty("points", out _));
            Assert.False(story.TryGetProperty("total_points", out _));
        }
    }

    [Theory]
    [InlineData("{\"id\":102}")]
    [InlineData("{\"id\":102,\"version\":\"unknown\"}")]
    [InlineData("{\"id\":102,\"version\":-1}")]
    [InlineData("{\"id\":0,\"version\":1}")]
    public async Task GetUserStoryAsync_RejectsMalformedIdentityOrVersion(string payload)
    {
        var handler = new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, "/api/v1/userstories/102", payload);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() => api.GetUserStoryAsync(102));

            Assert.Contains("user story", exception.Message);
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_RejectsNonpositiveIdBeforeHttp()
    {
        var handler = new FakeHttpMessageHandler();
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            await Assert.ThrowsAsync<ArgumentException>(() => api.GetUserStoryAsync(0));

            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task GetUserStoryAsync_PreservesStatusIdWhenLabelIsUnavailable()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                """{"id":102,"project":12,"status":77,"version":1}""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/userstory-statuses", "[]");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

            var story = await api.GetUserStoryAsync(102);

            Assert.Equal(77, story.StatusId);
            Assert.Null(story.Status);
            Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/userstory-statuses"));
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "permission denied")]
    [InlineData(HttpStatusCode.NotFound, "resource not found")]
    public async Task GetUserStoryTool_ReportsSafeHttpFailures(HttpStatusCode statusCode, string category)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                "{\"detail\":\"secret story body\"}",
                statusCode);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var tools = new UserStoryTools(new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

            var exception = await Assert.ThrowsAsync<McpException>(() => tools.GetUserStory(102));

            Assert.Contains(((int)statusCode).ToString(), exception.Message);
            Assert.Contains(category, exception.Message);
            Assert.DoesNotContain("secret story body", exception.Message);
        }
    }

    [Fact]
    public async Task GetUserStoryTool_ReportsTransportFailureInsteadOfEmptyStory()
    {
        var handler = new FakeHttpMessageHandler()
            .AddExceptionRoute(
                HttpMethod.Get,
                "/api/v1/userstories/102",
                new HttpRequestException("secret connection details"));
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var tools = new UserStoryTools(new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

            var exception = await Assert.ThrowsAsync<McpException>(() => tools.GetUserStory(102));

            Assert.Contains("transport failure", exception.Message);
            Assert.DoesNotContain("secret connection details", exception.Message);
        }
    }
}
