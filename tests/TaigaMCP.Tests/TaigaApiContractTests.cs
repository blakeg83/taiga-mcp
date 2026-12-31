using TaigaMCP.Api;
using TaigaMCP.Caching;
using TaigaMCP.Tools;
using System.Net;
using System.Text.Json;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class TaigaApiContractTests
{
    public static IEnumerable<object[]> InvalidIssues()
    {
        foreach (var method in new[] { "GET", "POST", "PATCH" })
        {
            yield return [method, "[]"];
            yield return [method, method == "POST"
                ? """{"id":42,"project":124,"version":0}"""
                : """{"id":44,"project":123,"version":0}"""];
            foreach (var field in new[] { "id", "project", "version" })
            {
                foreach (var value in new object?[] { null, -1, "secret", 1.5, 0 })
                {
                    if (field == "version" && value is 0)
                        continue;
                    var row = new Dictionary<string, object> { ["id"] = 42, ["project"] = 123, ["version"] = 1 };
                    if (value == null) row.Remove(field);
                    else row[field] = value;
                    yield return [method, JsonSerializer.Serialize(row)];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(InvalidIssues))]
    public async Task InvalidAuthoritativeIssueStopsBeforeMetadata(string method, string body)
    {
        var path = method == "POST" ? "/api/v1/issues" : "/api/v1/issues/42";
        var handler = new FakeHttpMessageHandler().AddJsonRoute(new HttpMethod(method), path, body);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));
            var error = await Assert.ThrowsAsync<TaigaRequestException>(() => ReadIssue(api, method));
            Assert.DoesNotContain("secret", error.Message);
            Assert.Equal(method != "GET", error.Message.Contains("may already have applied"));
            Assert.Equal(["POST /api/v1/auth", $"{method} {path}"],
                handler.Requests.Select(r => $"{r.Method} {r.Uri.PathAndQuery}"));
        }
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PATCH")]
    public async Task ExplicitVersionZeroIsEnriched(string method)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(new HttpMethod(method), method == "POST" ? "/api/v1/issues" : "/api/v1/issues/42",
                """{"id":42,"project":123,"version":0,"status":1}""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-statuses", """[{"id":1,"name":"Open"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/severities", "[]")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-types", "[]")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/priorities", "[]");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var issue = await ReadIssue(new IssueApi(transport, new IssueMetadataCache(transport)), method);
            Assert.Equal(0, issue.Version);
            Assert.Equal("Open", issue.Status);
            Assert.Equal(6, handler.Requests.Count);
            Assert.All(handler.Requests.Skip(2), r => Assert.Equal("?project=123", r.Uri.Query));
        }
    }

    private static Task<Models.IssueDto> ReadIssue(IssueApi api, string method)
        => method switch
        {
            "GET" => api.GetIssueAsync(42),
            "POST" => api.CreateIssueAsync(123, "Create", null, null, null, null, null, null, null),
            "PATCH" => api.UpdateIssueAsync(42, 0, subject: "Update"),
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };

    [Fact]
    public async Task GetIssueCommentsAsync_FiltersHiddenAndNonCommentHistory()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/history/issue/42",
                WorkItemHistoryFixtures.VisibilityPage.TrimEnd(']') +
                """,{"id":"field-change","comment":null},{"id":"empty","comment":""},{"comment":"No metadata"}]""");
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new IssueApi(new TaigaTransport(new TestHttpClientFactory(handler), auth), new IssueMetadataCache(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

        var comments = await api.GetIssueCommentsAsync(42);

        Assert.Equal(["visible", "last", null], comments.Select(item => item.Id));
        Assert.Equal(["  **Markdown**  ", "Last", "No metadata"], comments.Select(item => item.Comment));
        Assert.Equal("t2", comments[0].CreatedAt);
        Assert.Equal("Example", comments[0].User!.Name);
        Assert.Null(comments[2].CreatedAt);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(comments));
        Assert.Equal(2, handler.Requests.Count);
        var historyRequest = Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/history/issue/42"));
        Assert.Equal("/api/v1/history/issue/42", historyRequest.Uri.PathAndQuery);
        Assert.Equal("Bearer synthetic-token", historyRequest.Headers["Authorization"].Single());
    }

    [Fact]
    public async Task UpdateIssueAsync_ForwardsCallerVersionAndMapsReturnedIssue()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/issues/42",
                """
                {"id":42,"ref":7,"project":123,"subject":"Updated","status":1,"severity":2,"type":3,"priority":4,"version":6}
                """)
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-statuses", """[{"id":1,"name":"Open"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/severities", """[{"id":2,"name":"Normal"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-types", """[{"id":3,"name":"Bug"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/priorities", """[{"id":4,"name":"Normal"}]""");
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new IssueApi(new TaigaTransport(new TestHttpClientFactory(handler), auth), new IssueMetadataCache(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

        var issue = await api.UpdateIssueAsync(42, version: 5, subject: "Updated");

        Assert.Equal(6, issue.Version);
        Assert.Equal("Open", issue.Status);
        var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        using var body = JsonDocument.Parse(patch.Body);
        Assert.Equal(
            new[] { "subject", "version" },
            body.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(5, body.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("Updated", body.RootElement.GetProperty("subject").GetString());
        Assert.Equal("Bearer synthetic-token", patch.Headers["Authorization"].Single());
    }

    [Fact]
    public async Task ListUserStoriesAsync_MapsStatusAndNullableFields()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstory-statuses",
                """[{"id":10,"name":"Ready"}]""")
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories",
                """
                [{"id":90,"ref":12,"subject":"Ship fix","status":10,"assigned_to":null,"modified_date":"2026-09-28T12:02:00Z"}]
                """);
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new UserStoryApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

        var stories = await api.ListUserStoriesAsync(123, page: 2);

        var story = Assert.Single(stories);
        Assert.Equal(90, story.Id);
        Assert.Equal(12, story.Ref);
        Assert.Equal("Ready", story.Status);
        Assert.Null(story.AssignedTo);
        var request = Assert.Single(handler.Requests, item => item.Uri.AbsolutePath.EndsWith("/userstories"));
        Assert.Equal("2", ParseQuery(request.Uri).GetValueOrDefault("page"));
        Assert.Equal("false", ParseQuery(request.Uri).GetValueOrDefault("status__is_archived"));
        Assert.Equal("false", ParseQuery(request.Uri).GetValueOrDefault("status__is_closed"));
    }

    [Fact]
    public async Task AuthenticatedRequest_AttachesBearerButAuthRequestDoesNot()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/resolver", "{\"project\":123}");
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new ProjectApi(new TaigaTransport(new TestHttpClientFactory(handler), auth));

        Assert.Equal(123, await api.ResolveProjectIdAsync("demo project"));

        var authRequest = Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/auth"));
        Assert.False(authRequest.Headers.ContainsKey("Authorization"));
        var resolverRequest = Assert.Single(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("/resolver"));
        Assert.Equal("Bearer synthetic-token", resolverRequest.Headers["Authorization"].Single());
        Assert.Equal("demo%20project", resolverRequest.Uri.Query.Split("project=", StringSplitOptions.None).Last());
    }

    [Fact]
    public async Task IssueTools_GetIssue_OmitsNullAssignedToFromPublicJson()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/issues/42",
                """
                {"id":42,"ref":7,"project":123,"subject":"Unassigned","status":1,"severity":2,"type":3,"priority":4,"assigned_to":null,"version":3}
                """)
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-statuses", """[{"id":1,"name":"Open"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/severities", """[{"id":2,"name":"Normal"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-types", """[{"id":3,"name":"Bug"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/priorities", """[{"id":4,"name":"Normal"}]""")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/history/issue/42", "[]");
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new IssueApi(new TaigaTransport(new TestHttpClientFactory(handler), auth), new IssueMetadataCache(new TaigaTransport(new TestHttpClientFactory(handler), auth)));
        var tools = new IssueTools(api);

        var result = await tools.GetIssue(42);

        using var document = JsonDocument.Parse(result);
        var issue = document.RootElement.GetProperty("issue");
        Assert.False(issue.TryGetProperty("assigned_to", out _));
        Assert.Equal("Unassigned", issue.GetProperty("subject").GetString());
        Assert.Equal(3, issue.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"version\":[\"Invalid version\"]}", "400")]
    [InlineData(HttpStatusCode.Conflict, "{\"detail\":\"Version conflict\"}", "409")]
    public async Task UpdateIssueAsync_PropagatesVersionErrorStatus(
        HttpStatusCode statusCode,
        string errorBody,
        string expectedStatus)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Patch, "/api/v1/issues/42", errorBody, statusCode);
        var (http, auth) = TaigaTestClient.Create(handler);
        var api = new IssueApi(new TaigaTransport(new TestHttpClientFactory(handler), auth), new IssueMetadataCache(new TaigaTransport(new TestHttpClientFactory(handler), auth)));

        var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
            api.UpdateIssueAsync(42, version: 5, subject: "Updated"));

        Assert.Contains(expectedStatus, exception.Message);
        Assert.Contains("version", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> ParseQuery(Uri uri)
        => uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(
                parts => Uri.UnescapeDataString(parts[0]),
                parts => parts.Length == 1 ? string.Empty : Uri.UnescapeDataString(parts[1]),
                StringComparer.OrdinalIgnoreCase);
}
