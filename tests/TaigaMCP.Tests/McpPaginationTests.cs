using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Theory]
    [InlineData("list_issues", "issues")]
    [InlineData("list_user_stories", "userstories")]
    [InlineData("list_user_story_statuses", "userstory-statuses")]
    [InlineData("list_tasks", "tasks")]
    [InlineData("list_task_statuses", "task-statuses")]
    [InlineData("list_epics", "epics")]
    [InlineData("list_epic_statuses", "epic-statuses")]
    [InlineData("list_epic_user_stories", "epics/301/related_userstories")]
    [InlineData("list_project_members", "memberships")]
    [InlineData("list_points", "points")]
    [InlineData("list_project_roles", "roles")]
    [InlineData("list_sprints", "milestones")]
    [InlineData("list_wiki_pages", "wiki")]
    [InlineData("list_work_item_attachments", "issues/attachments")]
    [InlineData("list_work_item_comments", "history/issue/42")]
    [InlineData("get_work_item_history", "history/issue/42")]
    public async Task PageContracts_RequestExactlyOnePage(string tool, string route)
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var path = $"/api/v1/{route}";
        var legacy = tool is "list_issues" or "list_user_stories";
        var history = tool is "list_work_item_comments" or "get_work_item_history";
        var arguments = new Dictionary<string, object?> { ["page"] = 2 };
        if (tool == "list_epic_user_stories")
            arguments["epicId"] = 301;
        else if (!history)
            arguments["projectId"] = 123;
        if (history || tool == "list_work_item_attachments")
        {
            arguments["kind"] = "issue";
            arguments["id"] = 42;
        }

        async Task<JsonElement> ReadAsync(string body, Dictionary<string, string>? headers)
        {
            taiga.PageOverride = new(path, body, headers);
            var before = taiga.Requests.Count;
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: timeout.Token);
            Assert.False(result.IsError == true, GetText(result));
            var request = Assert.Single(taiga.Requests.Skip(before), r => r.PathAndQuery.Split('?')[0] == path);
            Assert.Equal("GET", request.Method);
            Assert.Contains("page=2", request.PathAndQuery.Split('?')[1].Split('&'));
            return JsonSerializer.Deserialize<JsonElement>(GetText(result));
        }

        var body = tool switch
        {
            "list_points" => """[{"id":21,"name":"Unknown","value":null,"order":0}]""",
            "list_issues" or "list_user_stories" => """[{"id":42,"project":123,"version":0}]""",
            "list_work_item_comments" or "get_work_item_history" => """[{"is_hidden":true,"comment":"secret"}]""",
            _ => "[]"
        };
        if (legacy)
        {
            var array = await ReadAsync(body, null);
            Assert.Equal(42, Assert.Single(array.EnumerateArray()).GetProperty("id").GetInt32());
            arguments["includePageInfo"] = true;
        }

        var valid = new Dictionary<string, string> { ["x-pagination-count"] = "12", ["x-pagination-next"] = "3" };
        var malformed = new Dictionary<string, string> { ["x-pagination-count"] = "-2", ["x-pagination-next"] = "invalid" };
        var items = AssertPage(await ReadAsync(body, valid), 12, 3, true);
        if (tool == "list_points")
        {
            var point = Assert.Single(items.EnumerateArray());
            Assert.Equal(JsonValueKind.Null, point.GetProperty("value").ValueKind);
            Assert.False(point.TryGetProperty("project", out _));
        }
        if (legacy)
            Assert.Equal(42, Assert.Single(items.EnumerateArray()).GetProperty("id").GetInt32());
        if (history)
            Assert.Empty(items.EnumerateArray());
        AssertPage(await ReadAsync(body, null), null, null, null);
        AssertPage(await ReadAsync(body, malformed), null, null, null);
        if (history)
        {
            const string wrapped = """{"count":8,"next":null,"results":[{"is_hidden":true}]}""";
            Assert.Empty(AssertPage(await ReadAsync(wrapped, null), 8, null, false).EnumerateArray());
            Assert.Empty(AssertPage(await ReadAsync(wrapped, valid), null, null, null).EnumerateArray());
        }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    private static JsonElement AssertPage(JsonElement page, int? total, int? next, bool? more)
    {
        Assert.Equal(["has_more", "items", "next_page", "page", "total"],
            page.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, page.GetProperty("page").GetInt32());
        Assert.Equal(total, page.GetProperty("total").Deserialize<int?>());
        Assert.Equal(next, page.GetProperty("next_page").Deserialize<int?>());
        Assert.Equal(more, page.GetProperty("has_more").Deserialize<bool?>());
        Assert.Equal(JsonValueKind.Array, page.GetProperty("items").ValueKind);
        return page.GetProperty("items");
    }
}
