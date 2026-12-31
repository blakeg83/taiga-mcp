using System.Text.Json;
using System.Net;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class WorkItemAttachmentListTests
{
    [Theory]
    [InlineData("issue", "issues", 456, 42)]
    [InlineData("issue", "issues", 123, 999)]
    [InlineData("epic", "epics", 456, 42)]
    [InlineData("epic", "epics", 123, 999)]
    [InlineData("task", "tasks", 456, 42)]
    [InlineData("task", "tasks", 123, 999)]
    [InlineData("user_story", "userstories", 456, 42)]
    [InlineData("user_story", "userstories", 123, 999)]
    public async Task RejectMixedAttachmentScope(string kind, string route, int project, int parent)
    {
        var path = $"/api/v1/{route}/attachments";
        var handler = new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, path, $$"""
            [{"id":901,"project":123,"object_id":42},
             {"id":902,"project":{{project}},"object_id":{{parent}},"name":"secret"}]
            """);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var tools = new WorkItemAttachmentTools(new WorkItemAttachmentApi(fixture.Transport));
            var error = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
                tools.ListWorkItemAttachments(kind, 42, 123, page: 2));
            Assert.Contains("different project or work item", error.Message);
            Assert.DoesNotContain("secret", error.Message);
            Assert.Equal(["/api/v1/auth", $"{path}?object_id=42&project=123&page=2"],
                handler.Requests.Select(r => r.Uri.PathAndQuery));
        }
    }

    [Theory]
    [InlineData("epic", "/api/v1/epics/attachments")]
    [InlineData("user_story", "/api/v1/userstories/attachments")]
    [InlineData("task", "/api/v1/tasks/attachments")]
    [InlineData("issue", "/api/v1/issues/attachments")]
    public async Task ListPage_UsesSharedRouteAndAllowlistedFilters(string kind, string path)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, path, AttachmentListFixtures.OneAttachment);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new WorkItemAttachmentApi(fixture.Transport);
            var page = await api.ListPageAsync(kind, id: 42, projectId: 123, page: 2);

            var attachment = Assert.Single(page.Items);
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(2, page.Page);
            Assert.Null(page.Total);
            Assert.Null(page.NextPage);
            Assert.Null(page.HasMore);
            Assert.Equal(901, attachment.Id);
            Assert.Equal(123, attachment.Project);
            Assert.Equal(42, attachment.ObjectId);
            Assert.Equal(7, attachment.Owner);
            Assert.Equal("spec & notes.txt", attachment.Name);
            Assert.Equal("A useful description", attachment.Description);
            Assert.Equal(3, attachment.Order);
            Assert.Equal(2048, attachment.Size);
            Assert.Equal("attachments/spec.txt", attachment.AttachedFile);
            Assert.Equal("https://files.example/901#token", attachment.Url);
            Assert.Equal("https://files.example/901/preview", attachment.PreviewUrl);
            Assert.Null(attachment.ThumbnailCardUrl);
            Assert.Equal("abc123", attachment.Sha1);
            Assert.False(attachment.IsDeprecated);
            Assert.False(attachment.FromComment);
            Assert.Equal("2026-10-02T12:00:00Z", attachment.CreatedDate);
            Assert.Equal("2026-10-02T12:01:00Z", attachment.ModifiedDate);

            var request = Assert.Single(handler.Requests, item => item.Uri.AbsolutePath == path);
            Assert.Equal("?object_id=42&project=123&page=2", request.Uri.Query);
        }
    }

    [Fact]
    public async Task ListTool_ReturnsStandardEnvelopeAndOmitsNullAttachmentFields()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/tasks/attachments",
                AttachmentListFixtures.NullableAttachment,
                headers: new Dictionary<string, string>
                {
                    ["x-pagination-count"] = "1",
                    ["x-pagination-next"] = "https://fake.taiga.test/api/v1/tasks/attachments?object_id=42&project=123&page=3"
                });
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var result = JsonSerializer.Deserialize<JsonElement>(await new WorkItemAttachmentTools(new WorkItemAttachmentApi(fixture.Transport))
                .ListWorkItemAttachments("task", 42, 123));

            Assert.Equal(1, result.GetProperty("page").GetInt32());
            Assert.Equal(1, result.GetProperty("total").GetInt32());
            Assert.Equal(3, result.GetProperty("next_page").GetInt32());
            Assert.True(result.GetProperty("has_more").GetBoolean());
            var item = Assert.Single(result.GetProperty("items").EnumerateArray());
            Assert.Equal(902, item.GetProperty("id").GetInt32());
            Assert.Equal(string.Empty, item.GetProperty("description").GetString());
            Assert.False(item.TryGetProperty("owner", out _));
            Assert.False(item.TryGetProperty("thumbnail_card_url", out _));
            Assert.False(item.TryGetProperty("content_type", out _));
        }
    }

    [Theory]
    [InlineData("wiki", "kind")]
    [InlineData("", "kind")]
    [InlineData("task", "id")]
    public async Task ListPage_RejectsUnsupportedKindOrNonpositiveIdBeforeHttp(string kind, string _)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/tasks/attachments", "[]");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var api = new WorkItemAttachmentApi(fixture.Transport);
            if (kind == "task")
                await Assert.ThrowsAsync<ArgumentException>(() => api.ListPageAsync(kind, 0, 123));
            else
                await Assert.ThrowsAsync<ArgumentException>(() => api.ListPageAsync(kind, 42, 123));

            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task ListPage_RejectsMalformedRequiredIdentity()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/epics/attachments",
                "[{\"id\":0,\"project\":123,\"object_id\":42}]");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("epic", 42, 123));

            Assert.Contains("attachment id", error.Message);
        }
    }

    [Fact]
    public async Task ListPage_EmptyPagePreservesMissingAndMalformedPaginationAsNull()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/userstories/attachments",
                "[]",
                headers: new Dictionary<string, string>
                {
                    ["x-paginated"] = "true",
                    ["x-pagination-count"] = "not-a-number",
                    ["x-pagination-next"] = "https://evil.example/attachments?page=8"
                });
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var page = await new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("user_story", 42, 123, page: 4);

            Assert.Empty(page.Items);
            Assert.Equal(4, page.Page);
            Assert.Null(page.Total);
            Assert.Null(page.NextPage);
            Assert.Null(page.HasMore);
        }
    }

    [Fact]
    public async Task ListPage_MissingPaginationHeadersRemainNull()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/attachments", "[]");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var page = await new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("epic", 42, 123);

            Assert.Empty(page.Items);
            Assert.Null(page.Total);
            Assert.Null(page.NextPage);
            Assert.Null(page.HasMore);
        }
    }

    [Fact]
    public async Task ListPage_RejectsNonpositivePageBeforeHttp()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/tasks/attachments", "[]");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("task", 42, 123, page: 0));

            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task ListPage_PropagatesCancellationThroughFakeHttpBoundary()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/epics/attachments", "[]");
        using (var fixture = TaigaTestClient.Create(handler))
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("epic", 42, 123, cancellationToken: cancellation.Token));

            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task ListPage_RejectsNonArrayResponse()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/tasks/attachments", "{\"items\":[]}");
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var error = await Assert.ThrowsAsync<TaigaRequestException>(() =>
                new WorkItemAttachmentApi(fixture.Transport).ListPageAsync("task", 42, 123));

            Assert.Contains("invalid work-item attachment list", error.Message);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "permission denied")]
    [InlineData(HttpStatusCode.NotFound, "resource not found")]
    public async Task ListTool_ReportsSafeHttpFailures(HttpStatusCode statusCode, string category)
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(
                HttpMethod.Get,
                "/api/v1/tasks/attachments",
                "{\"detail\":\"attachment secret\"}",
                statusCode);
        using (var fixture = TaigaTestClient.Create(handler))
        {
            var error = await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
                new WorkItemAttachmentTools(new WorkItemAttachmentApi(fixture.Transport))
                    .ListWorkItemAttachments("task", 42, 123));

            Assert.Contains(((int)statusCode).ToString(), error.Message);
            Assert.Contains(category, error.Message);
            Assert.DoesNotContain("attachment secret", error.Message);
        }
    }
}

internal static class AttachmentListFixtures
{
    public const string OneAttachment = """
        [{
          "id":901,
          "project":123,
          "object_id":42,
          "owner":7,
          "name":"spec & notes.txt",
          "description":"A useful description",
          "order":3,
          "size":2048,
          "attached_file":"attachments/spec.txt",
          "url":"https://files.example/901#token",
          "preview_url":"https://files.example/901/preview",
          "thumbnail_card_url":null,
          "sha1":"abc123",
          "is_deprecated":false,
          "from_comment":false,
          "created_date":"2026-10-02T12:00:00Z",
          "modified_date":"2026-10-02T12:01:00Z"
        }]
        """;

    public const string NullableAttachment = """
        [{
          "id":902,
          "project":123,
          "object_id":42,
          "name":"empty-description.txt",
          "description":"",
          "order":0,
          "size":0,
          "attached_file":"attachments/empty-description.txt",
          "url":"https://files.example/902",
          "preview_url":null,
          "thumbnail_card_url":null,
          "sha1":"",
          "is_deprecated":false,
          "from_comment":false
        }]
        """;
}
