using System.Net;
using System.Text.Json;
using TaigaMCP.Api;
using TaigaMCP.Caching;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class IssueUpdateTests
{
    [Theory]
    [InlineData("omitted")]
    [InlineData("set")]
    [InlineData("clear")]
    public async Task UpdateIssueAsync_UsesPresenceAwareAssignmentPayload(string assignmentCase)
    {
        var handler = CreateUpdateHandler(assignmentCase == "clear" ? null : assignmentCase == "set" ? 99 : null);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            _ = assignmentCase switch
            {
                "omitted" => await api.UpdateIssueAsync(42, version: 7, description: "Changed"),
                "set" => await api.UpdateIssueAsync(42, version: 7, description: "Changed", assigned_to: 99),
                "clear" => await api.UpdateIssueAsync(42, version: 7, description: "Changed", clearFields: ["assigned_to"]),
                _ => throw new InvalidOperationException()
            };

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
                Assert.Equal(99, root.GetProperty("assigned_to").GetInt32());
            else
            {
                Assert.True(root.TryGetProperty("assigned_to", out var assignedTo));
                Assert.Equal(JsonValueKind.Null, assignedTo.ValueKind);
            }
        }
    }

    [Fact]
    public async Task UpdateIssueAsync_DuplicateClearsRemainExplicitAtVersionZero()
    {
        var handler = CreateUpdateHandler(null);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));
            await api.UpdateIssueAsync(42, 0, description: "", tags: [],
                clearFields: ["assigned_to", "assigned_to"]);

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            var expected = JsonSerializer.Deserialize<JsonElement>(
                """{"version":0,"description":"","tags":[],"assigned_to":null}""");
            Assert.True(JsonElement.DeepEquals(expected, body.RootElement));
        }
    }

    [Theory]
    [InlineData("wrong-case")]
    [InlineData("milestone")]
    [InlineData("no-change")]
    [InlineData("version")]
    [InlineData("blank-comment")]
    [InlineData("unknown")]
    [InlineData("conflict")]
    public async Task UpdateIssueAsync_RejectsInvalidInputsBeforeHttp(string scenario)
    {
        var handler = new FakeHttpMessageHandler();
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            var exception = await Assert.ThrowsAsync<ArgumentException>(() => scenario switch
            {
                "wrong-case" => api.UpdateIssueAsync(42, 0, clearFields: ["Assigned_To"]),
                "milestone" => api.UpdateIssueAsync(42, 0, clearFields: ["milestone"]),
                "no-change" => api.UpdateIssueAsync(42, 0),
                "version" => api.UpdateIssueAsync(42, -1, clearFields: ["assigned_to"]),
                "blank-comment" => api.UpdateIssueAsync(42, 0, comment: "  "),
                "unknown" => api.UpdateIssueAsync(42, version: 7, clearFields: ["description"]),
                "conflict" => api.UpdateIssueAsync(42, version: 7, assigned_to: 99, clearFields: ["assigned_to"]),
                _ => throw new InvalidOperationException()
            });

            if (scenario is "unknown" or "conflict")
                Assert.Contains(scenario == "unknown" ? "unsupported" : "set and cleared", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task UpdateIssueAsync_AllowsExplicitClearAsTheOnlyChange()
    {
        var handler = CreateUpdateHandler(null);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            await api.UpdateIssueAsync(42, version: 7, clearFields: ["assigned_to"]);

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            AssertPatchProperties(body.RootElement, ["assigned_to", "version"]);
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("assigned_to").ValueKind);
            Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
        }
    }

    [Fact]
    public async Task UpdateIssueAsync_AllowsCommentOnlyUpdateWithoutSubject()
    {
        var handler = CreateUpdateHandler(null);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            await api.UpdateIssueAsync(42, version: 7, comment: "Returned to triage.");

            var patch = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
            using var body = JsonDocument.Parse(patch.Body);
            AssertPatchProperties(body.RootElement, ["comment", "version"]);
            Assert.False(body.RootElement.TryGetProperty("subject", out _));
            Assert.Equal("Returned to triage.", body.RootElement.GetProperty("comment").GetString());
            Assert.Equal(7, body.RootElement.GetProperty("version").GetInt32());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"status\":[\"invalid synthetic-token\"]}", "400", "status")]
    [InlineData(HttpStatusCode.Forbidden, "{\"detail\":\"secret synthetic-token\"}", "403", "permission denied")]
    [InlineData(HttpStatusCode.NotFound, "{\"detail\":\"secret synthetic-token\"}", "404", "resource not found")]
    [InlineData(HttpStatusCode.Conflict, "{\"detail\":\"Version conflict\"}", "409", "version")]
    public async Task UpdateIssueAsync_PropagatesSafeHttpStatusAndCategory(
        HttpStatusCode statusCode,
        string errorBody,
        string expectedStatus,
        string expectedDetail)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Patch, "/api/v1/issues/42", errorBody, statusCode);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateIssueAsync(42, version: 7, status: 1));

            Assert.Contains(expectedStatus, exception.Message);
            Assert.Contains(expectedDetail, exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic-token", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"id":42,"ref":7}""")]
    [InlineData("""{"id":42,"project":123,"version":null}""")]
    public async Task UpdateIssueAsync_MalformedSuccessResponseReportsUncertaintyWithoutRetry(string body)
    {
        var handler = new FakeHttpMessageHandler()
            .AddTextRoute(HttpMethod.Patch, "/api/v1/issues/42", body);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateIssueAsync(42, version: 7, status: 1));

            Assert.Contains("may already have applied", exception.Message);
            Assert.Equal(2, handler.Requests.Count);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        }
    }

    [Fact]
    public async Task UpdateIssueAsync_TransportFailureAttemptsOneWrite()
    {
        var handler = new FakeHttpMessageHandler()
            .AddExceptionRoute(HttpMethod.Patch, "/api/v1/issues/42", new HttpRequestException("secret synthetic-token"));
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var api = new IssueApi(transport, new IssueMetadataCache(transport));

            var exception = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                api.UpdateIssueAsync(42, version: 7, status: 1));

            Assert.Contains("transport failure", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("may already have applied", exception.Message);
            Assert.DoesNotContain("synthetic-token", exception.Message);
            Assert.Single(handler.Requests, request => request.Method == HttpMethod.Patch);
        }
    }

    private static FakeHttpMessageHandler CreateUpdateHandler(int? assignedTo)
    {
        var assignedJson = assignedTo.HasValue ? $"\"assigned_to\":{assignedTo.Value}," : "\"assigned_to\":null,";
        return new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Patch,
                "/api/v1/issues/42",
                $$"""
                {"id":42,"ref":7,"project":123,"subject":"Updated","status":1,"severity":2,"type":3,"priority":4,{{assignedJson}}"version":8}
                """
            )
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-statuses", "[{\"id\":1,\"name\":\"Open\"}]")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/severities", "[{\"id\":2,\"name\":\"Normal\"}]")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-types", "[{\"id\":3,\"name\":\"Bug\"}]")
            .AddJsonRoute(HttpMethod.Get, "/api/v1/priorities", "[{\"id\":4,\"name\":\"Normal\"}]");
    }

    private static void AssertPatchProperties(JsonElement body, params string[] expectedNames)
    {
        var actualNames = body.EnumerateObject().Select(property => property.Name);
        Assert.Equal(
            expectedNames.OrderBy(name => name, StringComparer.Ordinal),
            actualNames.OrderBy(name => name, StringComparer.Ordinal));
    }
}
