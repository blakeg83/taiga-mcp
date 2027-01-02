using System.Net;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TaigaMCP.Config;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public async Task ProductionServer_UserStoryNativeEstimatesAreMappedAndMalformedEstimatesAreSafeErrors()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        taiga.UserStory102ResponseBody =
            "{\"id\":102,\"ref\":18,\"project\":123,\"subject\":\"Estimated story\",\"status\":1,\"status_extra_info\":{\"name\":\"Ready\"},\"points\":{\"7\":23,\"8\":24},\"total_points\":5.5,\"version\":4}";
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var valid = await client.CallToolAsync(
            "get_user_story",
            new Dictionary<string, object?> { ["userStoryId"] = 102 },
            cancellationToken: timeout.Token);
        Assert.False(valid.IsError == true, GetText(valid));
        var validJson = JsonSerializer.Deserialize<JsonElement>(GetText(valid));
        Assert.Equal(23, validJson.GetProperty("points").GetProperty("7").GetInt32());
        Assert.Equal(24, validJson.GetProperty("points").GetProperty("8").GetInt32());
        Assert.Equal(5.5, validJson.GetProperty("total_points").GetDouble());

        taiga.UserStory102ResponseBody =
            "{\"id\":102,\"ref\":18,\"project\":123,\"subject\":\"Malformed story\",\"status\":1,\"status_extra_info\":{\"name\":\"Ready\"},\"points\":{\"7\":23,\"07\":24},\"version\":4}";
        var malformed = await client.CallToolAsync(
            "get_user_story",
            new Dictionary<string, object?> { ["userStoryId"] = 102 },
            cancellationToken: timeout.Token);
        Assert.True(malformed.IsError);
        Assert.Contains("duplicate role id", GetText(malformed), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("23", GetText(malformed));
        Assert.DoesNotContain("24", GetText(malformed));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_EstimationMetadataTools_AreDiscoverableAndBound()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var pointsTool = Assert.Single(tools, tool => tool.Name == "list_points");
        var rolesTool = Assert.Single(tools, tool => tool.Name == "list_project_roles");
        Assert.Contains("projectId", pointsTool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        Assert.Contains("projectId", rolesTool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        Assert.Contains("page", pointsTool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        Assert.Contains("page", rolesTool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));

        var points = await client.CallToolAsync(
            "list_points",
            new Dictionary<string, object?> { ["projectId"] = 123 },
            cancellationToken: timeout.Token);
        Assert.False(points.IsError == true, GetText(points));
        var pointsEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(points));
        Assert.Equal(1, pointsEnvelope.GetProperty("page").GetInt32());
        Assert.Equal(2, pointsEnvelope.GetProperty("total").GetInt32());
        Assert.Equal(2, pointsEnvelope.GetProperty("next_page").GetInt32());
        Assert.True(pointsEnvelope.GetProperty("has_more").GetBoolean());
        var pointsJson = pointsEnvelope.GetProperty("items");
        Assert.Equal(JsonValueKind.Null, pointsJson[0].GetProperty("value").ValueKind);
        Assert.Equal(0.5, pointsJson[1].GetProperty("value").GetDouble());
        Assert.Equal("/api/v1/points?project=123&page=1", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/points?", StringComparison.Ordinal)).PathAndQuery);

        var roles = await client.CallToolAsync(
            "list_project_roles",
            new Dictionary<string, object?> { ["projectId"] = 123 },
            cancellationToken: timeout.Token);
        Assert.False(roles.IsError == true, GetText(roles));
        var rolesEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(roles));
        Assert.Equal(1, rolesEnvelope.GetProperty("page").GetInt32());
        Assert.Equal(2, rolesEnvelope.GetProperty("total").GetInt32());
        Assert.Equal(2, rolesEnvelope.GetProperty("next_page").GetInt32());
        Assert.True(rolesEnvelope.GetProperty("has_more").GetBoolean());
        var rolesJson = rolesEnvelope.GetProperty("items");
        Assert.Equal(7, rolesJson[0].GetProperty("id").GetInt32());
        Assert.True(rolesJson[0].GetProperty("computable").GetBoolean());
        Assert.Equal("add_us", Assert.Single(rolesJson[0].GetProperty("permissions").EnumerateArray()).GetString());
        Assert.False(rolesJson[1].TryGetProperty("permissions", out _));
        Assert.Equal("/api/v1/roles?project=123&page=1", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/roles?", StringComparison.Ordinal)).PathAndQuery);

        taiga.PointsResponseBody = "[{\"id\":21,\"project\":123,\"name\":\"Overflow\",\"order\":0,\"value\":1e999}]";
        var overflow = await client.CallToolAsync(
            "list_points",
            new Dictionary<string, object?> { ["projectId"] = 123 },
            cancellationToken: timeout.Token);
        Assert.True(overflow.IsError);
        Assert.Contains("project point value", GetText(overflow), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Infinity", GetText(overflow), StringComparison.OrdinalIgnoreCase);

        var invalid = await client.CallToolAsync(
            "list_points",
            new Dictionary<string, object?> { ["projectId"] = 0 },
            cancellationToken: timeout.Token);
        Assert.True(invalid.IsError);
        Assert.Contains("projectId must be positive", GetText(invalid));
    }

    [Fact]
    public async Task ProductionServer_CurrentUserBoundary_IsSafeForOptionalFieldsAndErrors()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        async Task<CallToolResult> CallCurrentUser()
            => await client.CallToolAsync("get_current_user", new Dictionary<string, object?>(), cancellationToken: timeout.Token);

        taiga.CurrentUserResponseBody = "{\"id\":42}";
        var minimal = await CallCurrentUser();
        Assert.False(minimal.IsError == true);
        var minimalJson = JsonSerializer.Deserialize<JsonElement>(GetText(minimal));
        Assert.Equal(42, minimalJson.GetProperty("id").GetInt32());
        Assert.False(minimalJson.TryGetProperty("username", out _));
        Assert.False(minimalJson.TryGetProperty("full_name", out _));
        Assert.False(minimalJson.TryGetProperty("is_active", out _));

        taiga.CurrentUserResponseBody = "{\"id\":42,\"username\":\"false-user\",\"full_name\":\"False User\",\"is_active\":false,\"email\":\"mcp-private-sentinel\",\"auth_token\":\"mcp-token-sentinel\",\"roles\":[\"mcp-role-sentinel\"]}";
        var inactive = await CallCurrentUser();
        Assert.False(inactive.IsError == true);
        var inactiveJson = JsonSerializer.Deserialize<JsonElement>(GetText(inactive));
        Assert.False(inactiveJson.GetProperty("is_active").GetBoolean());
        Assert.DoesNotContain("mcp-private-sentinel", GetText(inactive));
        Assert.DoesNotContain("mcp-token-sentinel", GetText(inactive));
        Assert.DoesNotContain("mcp-role-sentinel", GetText(inactive));

        taiga.CurrentUserStatusCode = HttpStatusCode.Forbidden;
        taiga.CurrentUserResponseBody = "{\"detail\":\"mcp-forbidden-sentinel\"}";
        var forbidden = await CallCurrentUser();
        Assert.True(forbidden.IsError);
        Assert.Contains("403", GetText(forbidden));
        Assert.DoesNotContain("mcp-forbidden-sentinel", GetText(forbidden));

        taiga.CurrentUserStatusCode = HttpStatusCode.OK;
        taiga.CurrentUserResponseBody = "{\"id\":0,\"email\":\"mcp-malformed-sentinel\"}";
        var malformedIdentity = await CallCurrentUser();
        Assert.True(malformedIdentity.IsError);
        Assert.Contains("current-user identity", GetText(malformedIdentity));
        Assert.DoesNotContain("mcp-malformed-sentinel", GetText(malformedIdentity));

        taiga.CurrentUserResponseBody = "{\"id\":42,";
        var invalidJson = await CallCurrentUser();
        Assert.True(invalidJson.IsError);
        Assert.Contains("invalid JSON", GetText(invalidJson));
        Assert.DoesNotContain("mcp-invalid-json-sentinel", GetText(invalidJson));
        Assert.DoesNotContain(process.StderrLines, line =>
            line.Contains("mcp-private-sentinel", StringComparison.Ordinal) ||
            line.Contains("mcp-token-sentinel", StringComparison.Ordinal) ||
            line.Contains("mcp-role-sentinel", StringComparison.Ordinal) ||
            line.Contains("mcp-forbidden-sentinel", StringComparison.Ordinal) ||
            line.Contains("mcp-malformed-sentinel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProductionServer_AllToolsAndNullEmptyArguments_KeepContracts()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
            => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            foreach (var property in tool.JsonSchema.GetProperty("properties").EnumerateObject())
                Assert.False(string.IsNullOrWhiteSpace(property.Value.GetProperty("description").GetString()));
        }
        var currentUserTool = Assert.Single(tools, tool => tool.Name == "get_current_user");
        Assert.Empty(currentUserTool.JsonSchema.GetProperty("properties").EnumerateObject());
        Assert.DoesNotContain("cancellationToken", currentUserTool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        var currentUser = await Call("get_current_user", new());
        Assert.False(currentUser.IsError == true);
        var currentUserJson = JsonSerializer.Deserialize<JsonElement>(GetText(currentUser));
        Assert.Equal(42, currentUserJson.GetProperty("id").GetInt32());
        Assert.Equal("integration-user", currentUserJson.GetProperty("username").GetString());
        Assert.Equal("Integration User", currentUserJson.GetProperty("full_name").GetString());
        Assert.True(currentUserJson.GetProperty("is_active").GetBoolean());
        var currentUserId = currentUserJson.GetProperty("id").GetInt32();
        Assert.False(currentUserJson.TryGetProperty("email", out _));
        Assert.False(currentUserJson.TryGetProperty("auth_token", out _));
        Assert.False(currentUserJson.TryGetProperty("roles", out _));
        Assert.Contains(taiga.Requests, request => request.Method == "GET" && request.PathAndQuery == "/api/v1/users/me");
        foreach (var member in new string?[] { null, "" })
        {
            Assert.False((await Call("list_projects", new() { ["member"] = member })).IsError == true);
            Assert.DoesNotContain("member=", taiga.Requests.Last().PathAndQuery);
        }
        Assert.False((await Call("resolve_project", new() { ["slug"] = "demo" })).IsError == true);
        foreach (var name in new[] { "list_issues", "list_user_stories", "list_user_story_statuses", "list_tasks", "list_epics", "list_issue_statuses", "list_issue_priorities", "list_issue_severities", "list_issue_types" })
            Assert.False((await Call(name, new() { ["projectId"] = 123 })).IsError == true);
        Assert.False((await Call("get_epic", new() { ["epicId"] = 301 })).IsError == true);
        Assert.True((await Call("get_epic", new() { ["epicId"] = 0 })).IsError == true);
        var epicStatuses = await Call("list_epic_statuses", new() { ["projectId"] = 123 });
        Assert.False(epicStatuses.IsError == true, GetText(epicStatuses));
        var epicStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(epicStatuses));
        var selectedEpicStatusId = Assert.Single(
            epicStatusEnvelope.GetProperty("items").EnumerateArray(),
            status => status.GetProperty("id").GetInt32() == 7)
            .GetProperty("id")
            .GetInt32();
        Assert.Equal("/api/v1/epic-statuses?project=123&page=1", taiga.Requests.Last(request =>
            request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epic-statuses?", StringComparison.Ordinal)).PathAndQuery);
        var createdEpic = await Call("create_epic", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Integration epic"
        });
        Assert.False(createdEpic.IsError == true);
        var createdEpicJson = JsonSerializer.Deserialize<JsonElement>(GetText(createdEpic));
        Assert.Equal(301, createdEpicJson.GetProperty("id").GetInt32());
        Assert.Equal(12, createdEpicJson.GetProperty("ref").GetInt32());
        Assert.Equal(4, createdEpicJson.GetProperty("version").GetInt32());
        var createdEpicRequest = Assert.Single(taiga.Requests, request =>
            request.Method == "POST" && request.PathAndQuery == "/api/v1/epics");
        var createdEpicBody = JsonSerializer.Deserialize<JsonElement>(createdEpicRequest.Body);
        Assert.Equal(new[] { "project", "subject" }, createdEpicBody.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(123, createdEpicBody.GetProperty("project").GetInt32());
        Assert.Equal("Integration epic", createdEpicBody.GetProperty("subject").GetString());
        var populatedEpic = await Call("create_epic", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Integration epic",
            ["description"] = "  Group saved-search delivery work.  ",
            ["status"] = selectedEpicStatusId,
            ["assigned_to"] = 42,
            ["color"] = "#336699",
            ["tags"] = new[] { "search", "saved" }
        });
        Assert.False(populatedEpic.IsError == true);
        var populatedEpicBody = JsonSerializer.Deserialize<JsonElement>(
            taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/epics").Body);
        Assert.Equal(
            new[] { "assigned_to", "color", "description", "project", "status", "subject", "tags" },
            populatedEpicBody.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("  Group saved-search delivery work.  ", populatedEpicBody.GetProperty("description").GetString());
        Assert.Equal(selectedEpicStatusId, populatedEpicBody.GetProperty("status").GetInt32());
        Assert.Equal(42, populatedEpicBody.GetProperty("assigned_to").GetInt32());
        Assert.Equal("#336699", populatedEpicBody.GetProperty("color").GetString());
        Assert.Equal(new[] { "search", "saved" }, populatedEpicBody.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        Assert.False((await Call("get_user_story", new() { ["userStoryId"] = 90 })).IsError == true);
        var createdStory = await Call("create_user_story", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Created backlog story"
        });
        Assert.False(createdStory.IsError == true);
        var createdStoryJson = JsonSerializer.Deserialize<JsonElement>(GetText(createdStory));
        Assert.Equal(102, createdStoryJson.GetProperty("id").GetInt32());
        Assert.Equal(4, createdStoryJson.GetProperty("version").GetInt32());
        Assert.Empty(createdStoryJson.GetProperty("tags").EnumerateArray());
        Assert.False(createdStoryJson.TryGetProperty("assigned_to", out _));
        Assert.False(createdStoryJson.TryGetProperty("milestone", out _));
        var createdStoryRequest = Assert.Single(taiga.Requests, request =>
            request.Method == "POST" && request.PathAndQuery == "/api/v1/userstories");
        var createdStoryBody = JsonSerializer.Deserialize<JsonElement>(createdStoryRequest.Body);
        Assert.Equal(new[] { "project", "subject" }, createdStoryBody.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(123, createdStoryBody.GetProperty("project").GetInt32());
        Assert.Equal("Created backlog story", createdStoryBody.GetProperty("subject").GetString());
        var minimalReadBack = await Call("get_user_story", new() { ["userStoryId"] = createdStoryJson.GetProperty("id").GetInt32() });
        Assert.False(minimalReadBack.IsError == true);
        var minimalReadBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(minimalReadBack));
        Assert.Equal(102, minimalReadBackJson.GetProperty("id").GetInt32());
        Assert.Equal(18, minimalReadBackJson.GetProperty("ref").GetInt32());
        Assert.Equal(4, minimalReadBackJson.GetProperty("version").GetInt32());
        var populatedStory = await Call("create_user_story", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Assigned sprint story",
            ["description"] = "  Acceptance: the story can be reopened.  ",
            ["status"] = 2,
            ["assigned_to"] = currentUserId,
            ["tags"] = new[] { "search", "saved" },
            ["milestoneId"] = 55
        });
        Assert.False(populatedStory.IsError == true);
        var populatedStoryJson = JsonSerializer.Deserialize<JsonElement>(GetText(populatedStory));
        Assert.Equal(103, populatedStoryJson.GetProperty("id").GetInt32());
        Assert.Equal(19, populatedStoryJson.GetProperty("ref").GetInt32());
        Assert.Equal(5, populatedStoryJson.GetProperty("version").GetInt32());
        Assert.Equal("  Acceptance: the story can be reopened.  ", populatedStoryJson.GetProperty("description").GetString());
        Assert.Equal(2, populatedStoryJson.GetProperty("status_id").GetInt32());
        Assert.Equal("In Progress", populatedStoryJson.GetProperty("status").GetString());
        Assert.Equal(42, populatedStoryJson.GetProperty("assigned_to").GetInt32());
        Assert.Equal(55, populatedStoryJson.GetProperty("milestone").GetInt32());
        Assert.Equal(new[] { "search", "saved" }, populatedStoryJson.GetProperty("tags").EnumerateArray().Select(tag => tag[0].GetString()));
        var populatedBody = JsonSerializer.Deserialize<JsonElement>(
            taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/userstories").Body);
        Assert.Equal(
            new[] { "assigned_to", "description", "milestone", "project", "status", "subject", "tags" },
            populatedBody.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("  Acceptance: the story can be reopened.  ", populatedBody.GetProperty("description").GetString());
        Assert.Equal(2, populatedBody.GetProperty("status").GetInt32());
        Assert.Equal(42, populatedBody.GetProperty("assigned_to").GetInt32());
        Assert.Equal(55, populatedBody.GetProperty("milestone").GetInt32());
        Assert.Equal(new[] { "search", "saved" }, populatedBody.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        var populatedReadBack = await Call("get_user_story", new() { ["userStoryId"] = populatedStoryJson.GetProperty("id").GetInt32() });
        Assert.False(populatedReadBack.IsError == true);
        var populatedReadBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(populatedReadBack));
        Assert.Equal(103, populatedReadBackJson.GetProperty("id").GetInt32());
        Assert.Equal(19, populatedReadBackJson.GetProperty("ref").GetInt32());
        Assert.Equal(5, populatedReadBackJson.GetProperty("version").GetInt32());
        Assert.Equal(42, populatedReadBackJson.GetProperty("assigned_to").GetInt32());
        Assert.Equal(55, populatedReadBackJson.GetProperty("milestone").GetInt32());
        Assert.Contains(taiga.Requests, request => request.Method == "GET" && request.PathAndQuery == "/api/v1/userstories/102");
        Assert.Contains(taiga.Requests, request => request.Method == "GET" && request.PathAndQuery == "/api/v1/userstories/103");

        var updatedStory = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = 4,
            ["clearFields"] = new[] { "milestone" },
            ["comment"] = "Move back to backlog."
        });
        Assert.False(updatedStory.IsError == true);
        var updatedStoryJson = JsonSerializer.Deserialize<JsonElement>(GetText(updatedStory));
        Assert.Equal(102, updatedStoryJson.GetProperty("id").GetInt32());
        Assert.Equal(5, updatedStoryJson.GetProperty("version").GetInt32());
        Assert.False(updatedStoryJson.TryGetProperty("milestone", out _));
        var updatedStoryRequest = Assert.Single(taiga.Requests, request =>
            request.Method == "PATCH" && request.PathAndQuery == "/api/v1/userstories/102");
        var updatedStoryBody = JsonSerializer.Deserialize<JsonElement>(updatedStoryRequest.Body);
        AssertPatchProperties(updatedStoryBody, "comment", "milestone", "version");
        Assert.Equal(JsonValueKind.Null, updatedStoryBody.GetProperty("milestone").ValueKind);
        Assert.Equal(4, updatedStoryBody.GetProperty("version").GetInt32());

        var detail = await Call("get_issue", new() { ["issueId"] = 42 });
        Assert.False(detail.IsError == true);
        var issueDetail = JsonSerializer.Deserialize<JsonElement>(GetText(detail));
        Assert.False(issueDetail.GetProperty("issue").TryGetProperty("assigned_to", out _));
        Assert.DoesNotContain("secret", GetText(detail));
        var legacyComments = issueDetail.GetProperty("comments");
        Assert.Equal(2, legacyComments.GetArrayLength());
        Assert.Equal("  **Markdown**  ", legacyComments[0].GetProperty("comment").GetString());
        Assert.Equal("t2", legacyComments[0].GetProperty("created_at").GetString());
        Assert.Equal("last", legacyComments[1].GetProperty("id").GetString());
        Assert.False((await Call("create_issue", new() { ["projectId"] = 123, ["subject"] = "Created" })).IsError == true);
        var createBody = JsonSerializer.Deserialize<JsonElement>(taiga.Requests.Single(r => r.Method == "POST" && r.PathAndQuery == "/api/v1/issues").Body);
        Assert.False(createBody.TryGetProperty("description", out _));

        Assert.False((await Call("update_issue", new()
        {
            ["issueId"] = 42,
            ["version"] = 0,
            ["description"] = "",
            ["tags"] = Array.Empty<string>()
        })).IsError == true);
        var body = JsonSerializer.Deserialize<JsonElement>(taiga.Requests.Single(r => r.Method == "PATCH" && r.PathAndQuery == "/api/v1/issues/42").Body);
        AssertPatchProperties(body, "description", "tags", "version");
        Assert.False(body.TryGetProperty("subject", out _));
        Assert.Equal("", body.GetProperty("description").GetString());
        Assert.Equal(0, body.GetProperty("tags").GetArrayLength());
        Assert.Equal(0, body.GetProperty("version").GetInt32());

        Assert.False((await Call("update_issue", new()
        {
            ["issueId"] = 42,
            ["version"] = 1,
            ["status"] = 1
        })).IsError == true);
        body = JsonSerializer.Deserialize<JsonElement>(taiga.Requests.Last(request => request.Method == "PATCH").Body);
        AssertPatchProperties(body, "status", "version");
        Assert.False(body.TryGetProperty("subject", out _));
        Assert.Equal(1, body.GetProperty("status").GetInt32());
        Assert.Equal(1, body.GetProperty("version").GetInt32());

        Assert.False((await Call("update_issue", new()
        {
            ["issueId"] = 42,
            ["version"] = 2,
            ["clearFields"] = new[] { "assigned_to" }
        })).IsError == true);
        body = JsonSerializer.Deserialize<JsonElement>(taiga.Requests.Last(request => request.Method == "PATCH").Body);
        AssertPatchProperties(body, "assigned_to", "version");
        Assert.True(body.TryGetProperty("assigned_to", out var assignedTo));
        Assert.Equal(JsonValueKind.Null, assignedTo.ValueKind);
        Assert.Equal(2, body.GetProperty("version").GetInt32());

        Assert.False((await Call("update_issue", new()
        {
            ["issueId"] = 42,
            ["version"] = 3,
            ["comment"] = "Returned to triage."
        })).IsError == true);
        body = JsonSerializer.Deserialize<JsonElement>(taiga.Requests.Last(request => request.Method == "PATCH").Body);
        AssertPatchProperties(body, "comment", "version");
        Assert.False(body.TryGetProperty("subject", out _));
        Assert.Equal("Returned to triage.", body.GetProperty("comment").GetString());
        Assert.Equal(3, body.GetProperty("version").GetInt32());

        foreach (var (kind, id, version, path) in new[]
        {
            ("issue", 42, 1, "/api/v1/issues/42"),
            ("user_story", 102, 5, "/api/v1/userstories/102"),
            ("task", 203, 2, "/api/v1/tasks/203"),
            ("epic", 301, 4, "/api/v1/epics/301")
        })
        {
            var comment = await Call("add_work_item_comment", new()
            {
                ["kind"] = kind,
                ["id"] = id,
                ["version"] = version,
                ["text"] = "**Progress**\n@alice — revisión ✓"
            });
            Assert.False(comment.IsError == true, GetText(comment));
            var receipt = JsonSerializer.Deserialize<JsonElement>(GetText(comment));
            Assert.Equal(kind, receipt.GetProperty("kind").GetString());
            Assert.Equal(id, receipt.GetProperty("id").GetInt32());
            Assert.Equal(version + 1, receipt.GetProperty("version").GetInt32());
            Assert.True(receipt.GetProperty("comment_submitted").GetBoolean());
            var request = taiga.Requests.Last(item => item.Method == "PATCH" && item.PathAndQuery == path);
            using var commentBody = JsonDocument.Parse(request.Body);
            AssertPatchProperties(commentBody.RootElement, "comment", "version");
            Assert.Equal("**Progress**\n@alice — revisión ✓", commentBody.RootElement.GetProperty("comment").GetString());
            Assert.Equal(version, commentBody.RootElement.GetProperty("version").GetInt32());
        }

        foreach (var (kind, id, route) in new[]
        {
            ("issue", 42, "issue"),
            ("user_story", 102, "userstory"),
            ("task", 203, "task"),
            ("epic", 301, "epic")
        })
        {
            var comments = await Call("list_work_item_comments", new()
            {
                ["kind"] = kind,
                ["id"] = id
            });
            Assert.False(comments.IsError == true, GetText(comments));
            var envelope = JsonSerializer.Deserialize<JsonElement>(GetText(comments));
            var items = envelope.GetProperty("items").EnumerateArray().ToArray();
            var matching = items
                .Where(item => item.GetProperty("comment").GetString() == "**Progress**\n@alice — revisión ✓")
                .ToArray();
            Assert.True(matching.Length == 1, $"{kind} history did not contain the submitted comment: {GetText(comments)}");
            var submitted = matching[0];
            Assert.StartsWith("integration-comment-", submitted.GetProperty("id").GetString(), StringComparison.Ordinal);
            Assert.Equal("2026-09-29T12:00:00Z", submitted.GetProperty("created_at").GetString());
            Assert.Equal(42, submitted.GetProperty("user").GetProperty("id").GetInt32());
            Assert.Equal(
                $"/api/v1/history/{route}/{id}?type=comment&page=1",
                taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith($"/api/v1/history/{route}/{id}", StringComparison.Ordinal)).PathAndQuery);
            Assert.DoesNotContain(taiga.Requests, request => request.PathAndQuery.Contains("comment_versions", StringComparison.Ordinal));

            var history = await Call("get_work_item_history", new()
            {
                ["kind"] = kind,
                ["id"] = id
            });
            Assert.False(history.IsError == true, GetText(history));
            var historyEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(history));
            var historyItem = Assert.Single(
                historyEnvelope.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("comment").GetString() == "**Progress**\n@alice — revisión ✓");
            Assert.Equal(1, historyItem.GetProperty("type").GetInt32());
            Assert.Equal(
                $"/api/v1/history/{route}/{id}?page=1",
                taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith($"/api/v1/history/{route}/{id}", StringComparison.Ordinal)).PathAndQuery);
        }

        var count = taiga.Requests.Count;
        var invalidKind = await Call("add_work_item_comment", new()
        {
            ["kind"] = "feature",
            ["id"] = 203,
            ["version"] = 2,
            ["text"] = "not submitted"
        });
        Assert.True(invalidKind.IsError);
        var blankComment = await Call("add_work_item_comment", new()
        {
            ["kind"] = "task",
            ["id"] = 203,
            ["version"] = 2,
            ["text"] = " "
        });
        Assert.True(blankComment.IsError);
        var negativeVersion = await Call("add_work_item_comment", new()
        {
            ["kind"] = "task",
            ["id"] = 203,
            ["version"] = -1,
            ["text"] = "not submitted"
        });
        Assert.True(negativeVersion.IsError);
        Assert.Equal(count, taiga.Requests.Count);
        var invalidCreate = await Call("create_user_story", new() { ["projectId"] = 123, ["subject"] = " " });
        Assert.True(invalidCreate.IsError);
        Assert.Contains("subject must not be blank", GetText(invalidCreate));
        var invalid = await Call("update_issue", new() { ["issueId"] = 42, ["subject"] = null, ["version"] = 1 });
        Assert.True(invalid.IsError);
        Assert.Contains("requires a change", GetText(invalid));
        Assert.True((await Call("list_issues", new() { ["projectId"] = 0 })).IsError);
        Assert.True((await Call("resolve_project", new() { ["slug"] = " " })).IsError);
        Assert.Equal(count, taiga.Requests.Count);
    }

    [Fact]
    public async Task ProductionServer_UpdateUserStory_ReadsBackStateAndBindsOptionalArguments()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
            => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

        var sprintPage = await Call("list_sprints", new()
        {
            ["projectId"] = 123,
            ["closed"] = false
        });
        Assert.False(sprintPage.IsError == true, GetText(sprintPage));
        var sprintEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(sprintPage));
        var milestoneId = sprintEnvelope.GetProperty("items")[0].GetProperty("id").GetInt32();
        Assert.Equal(55, milestoneId);
        Assert.Equal("/api/v1/milestones?project=123&page=1&closed=false", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/milestones?", StringComparison.Ordinal)).PathAndQuery);

        var statusPage = await Call("list_user_story_statuses", new()
        {
            ["projectId"] = 123,
            ["page"] = 1
        });
        Assert.False(statusPage.IsError == true, GetText(statusPage));
        var statusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(statusPage));
        var statusItems = statusEnvelope.GetProperty("items").EnumerateArray().ToArray();
        Assert.All(statusItems, status => Assert.True(status.TryGetProperty("is_archived", out _), GetText(statusPage)));
        var closedStatus = Assert.Single(statusItems, status =>
            status.TryGetProperty("is_closed", out var isClosed) && isClosed.GetBoolean());
        Assert.Equal("Terminado", closedStatus.GetProperty("name").GetString());
        Assert.False(closedStatus.GetProperty("is_archived").GetBoolean());
        Assert.Equal(1, closedStatus.GetProperty("order").GetInt32());
        Assert.False(closedStatus.TryGetProperty("wip_limit", out _));
        Assert.True(closedStatus.TryGetProperty("id", out _), GetText(statusPage));
        var closedStatusId = closedStatus.GetProperty("id").GetInt32();
        var readyStatus = Assert.Single(statusItems, status =>
            status.GetProperty("id").GetInt32() == 1);
        Assert.Equal(0, readyStatus.GetProperty("wip_limit").GetInt32());
        var archivedStatus = Assert.Single(statusItems, status =>
            status.GetProperty("id").GetInt32() == 3);
        Assert.False(archivedStatus.GetProperty("is_closed").GetBoolean());
        Assert.True(archivedStatus.GetProperty("is_archived").GetBoolean());
        Assert.False(archivedStatus.TryGetProperty("color", out _));
        Assert.False(archivedStatus.TryGetProperty("wip_limit", out _));

        var before = await Call("get_user_story", new() { ["userStoryId"] = 102 });
        Assert.False(before.IsError == true);
        var beforeJson = JsonSerializer.Deserialize<JsonElement>(GetText(before));
        var fetchedStoryVersion = beforeJson.GetProperty("version").GetInt32();
        Assert.Equal(4, fetchedStoryVersion);
        Assert.False(beforeJson.TryGetProperty("milestone", out _));

        var placedInSprint = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = fetchedStoryVersion,
            ["milestoneId"] = milestoneId
        });
        Assert.False(placedInSprint.IsError == true);
        var placedJson = JsonSerializer.Deserialize<JsonElement>(GetText(placedInSprint));
        Assert.Equal(5, placedJson.GetProperty("version").GetInt32());
        Assert.Equal(55, placedJson.GetProperty("milestone").GetInt32());
        var placedBody = JsonSerializer.Deserialize<JsonElement>(GetLastStoryPatch(taiga).Body);
        AssertPatchProperties(placedBody, "milestone", "version");
        Assert.Equal(fetchedStoryVersion, placedBody.GetProperty("version").GetInt32());
        Assert.Equal(milestoneId, placedBody.GetProperty("milestone").GetInt32());

        var changedFields = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = 5,
            ["status"] = 2,
            ["assigned_to"] = 42,
            ["milestoneId"] = null
        });
        Assert.False(changedFields.IsError == true);
        var changedJson = JsonSerializer.Deserialize<JsonElement>(GetText(changedFields));
        Assert.Equal(6, changedJson.GetProperty("version").GetInt32());
        Assert.Equal(2, changedJson.GetProperty("status_id").GetInt32());
        Assert.Equal(42, changedJson.GetProperty("assigned_to").GetInt32());
        Assert.Equal(55, changedJson.GetProperty("milestone").GetInt32());
        var changedBody = JsonSerializer.Deserialize<JsonElement>(GetLastStoryPatch(taiga).Body);
        AssertPatchProperties(changedBody, "assigned_to", "status", "version");
        Assert.False(changedBody.TryGetProperty("milestone", out _));

        var clearedSprint = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = 6,
            ["clearFields"] = new[] { "milestone" },
            ["comment"] = "Move back to backlog."
        });
        Assert.False(clearedSprint.IsError == true);
        var clearedJson = JsonSerializer.Deserialize<JsonElement>(GetText(clearedSprint));
        Assert.Equal(7, clearedJson.GetProperty("version").GetInt32());
        Assert.False(clearedJson.TryGetProperty("milestone", out _));
        var clearedBody = JsonSerializer.Deserialize<JsonElement>(GetLastStoryPatch(taiga).Body);
        AssertPatchProperties(clearedBody, "comment", "milestone", "version");
        Assert.Equal(JsonValueKind.Null, clearedBody.GetProperty("milestone").ValueKind);

        var readBack = await Call("get_user_story", new() { ["userStoryId"] = 102 });
        Assert.False(readBack.IsError == true);
        var readBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(readBack));
        Assert.Equal(7, readBackJson.GetProperty("version").GetInt32());
        Assert.Equal(2, readBackJson.GetProperty("status_id").GetInt32());
        Assert.Equal(42, readBackJson.GetProperty("assigned_to").GetInt32());
        Assert.Equal("Created backlog story", readBackJson.GetProperty("subject").GetString());
        Assert.Equal("Acceptance: the story can be reopened.", readBackJson.GetProperty("description").GetString());
        Assert.False(readBackJson.TryGetProperty("milestone", out _));

        var emptyFields = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = 7,
            ["description"] = string.Empty,
            ["tags"] = Array.Empty<string>()
        });
        Assert.False(emptyFields.IsError == true);
        var emptyJson = JsonSerializer.Deserialize<JsonElement>(GetText(emptyFields));
        Assert.Equal(string.Empty, emptyJson.GetProperty("description").GetString());
        Assert.Empty(emptyJson.GetProperty("tags").EnumerateArray());
        var emptyBody = JsonSerializer.Deserialize<JsonElement>(GetLastStoryPatch(taiga).Body);
        AssertPatchProperties(emptyBody, "description", "tags", "version");

        var current = await Call("get_user_story", new() { ["userStoryId"] = 102 });
        Assert.False(current.IsError == true);
        var currentJson = JsonSerializer.Deserialize<JsonElement>(GetText(current));
        var transition = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = currentJson.GetProperty("version").GetInt32(),
            ["status"] = closedStatusId
        });
        Assert.False(transition.IsError == true, GetText(transition));
        var transitionJson = JsonSerializer.Deserialize<JsonElement>(GetText(transition));
        Assert.Equal(closedStatusId, transitionJson.GetProperty("status_id").GetInt32());
        Assert.Equal(currentJson.GetProperty("version").GetInt32() + 1, transitionJson.GetProperty("version").GetInt32());
        var transitionBody = JsonSerializer.Deserialize<JsonElement>(GetLastStoryPatch(taiga).Body);
        AssertPatchProperties(transitionBody, "status", "version");
        Assert.Equal(closedStatusId, transitionBody.GetProperty("status").GetInt32());
        Assert.Equal(currentJson.GetProperty("version").GetInt32(), transitionBody.GetProperty("version").GetInt32());

        var patchCount = taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/userstories/102");
        var missingVersion = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["status"] = 1
        });
        Assert.True(missingVersion.IsError);
        Assert.Equal(patchCount, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/userstories/102"));

        taiga.UserStoryUpdateStatusCode = System.Net.HttpStatusCode.Forbidden;
        var failed = await Call("update_user_story", new()
        {
            ["userStoryId"] = 102,
            ["version"] = 9,
            ["status"] = 1
        });
        Assert.True(failed.IsError);
        Assert.Contains("403", GetText(failed));
        Assert.Contains("permission denied", GetText(failed), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthetic update secret", GetText(failed));
        Assert.Equal(patchCount + 1, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/userstories/102"));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_CreateEpic_ReadsBackAndReportsSafeFailures()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
            => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

        var created = await Call("create_epic", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Integration epic"
        });
        Assert.False(created.IsError == true, GetText(created));
        var createdJson = JsonSerializer.Deserialize<JsonElement>(GetText(created));
        Assert.Equal(301, createdJson.GetProperty("id").GetInt32());
        Assert.Equal(12, createdJson.GetProperty("ref").GetInt32());
        Assert.Equal(4, createdJson.GetProperty("version").GetInt32());
        var minimalBody = JsonSerializer.Deserialize<JsonElement>(
            taiga.Requests.Single(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/epics").Body);
        Assert.Equal(new[] { "project", "subject" }, minimalBody.EnumerateObject().Select(property => property.Name).ToArray());

        var readBack = await Call("get_epic", new() { ["epicId"] = createdJson.GetProperty("id").GetInt32() });
        Assert.False(readBack.IsError == true, GetText(readBack));
        var readBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(readBack));
        Assert.Equal(301, readBackJson.GetProperty("id").GetInt32());
        Assert.Equal(4, readBackJson.GetProperty("version").GetInt32());

        var populated = await Call("create_epic", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Integration epic",
            ["description"] = "  Group saved-search delivery work.  ",
            ["status"] = 7,
            ["assigned_to"] = 42,
            ["color"] = "#336699",
            ["tags"] = new[] { "search", "saved" }
        });
        Assert.False(populated.IsError == true, GetText(populated));
        var populatedBody = JsonSerializer.Deserialize<JsonElement>(
            taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/epics").Body);
        Assert.Equal("  Group saved-search delivery work.  ", populatedBody.GetProperty("description").GetString());
        Assert.Equal(7, populatedBody.GetProperty("status").GetInt32());
        Assert.Equal(42, populatedBody.GetProperty("assigned_to").GetInt32());
        Assert.Equal("#336699", populatedBody.GetProperty("color").GetString());
        Assert.Equal(new[] { "search", "saved" }, populatedBody.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        Assert.DoesNotContain(taiga.Requests, request => request.PathAndQuery.Contains("related_userstories", StringComparison.Ordinal));
        Assert.DoesNotContain(taiga.Requests, request => request.PathAndQuery.EndsWith("/projects", StringComparison.Ordinal));

        taiga.EpicCreateStatusCode = System.Net.HttpStatusCode.BadRequest;
        taiga.EpicCreateErrorBody = "{\"project\":[\"epics are disabled\"],\"status\":[\"invalid status\"],\"color\":[\"invalid color\"],\"detail\":\"secret disabled-project details\"}";
        var disabled = await Call("create_epic", new()
        {
            ["projectId"] = 123,
            ["subject"] = "Disabled epic",
            ["status"] = 99,
            ["color"] = "not-a-color"
        });
        Assert.True(disabled.IsError == true);
        Assert.Contains("400", GetText(disabled));
        Assert.Contains("project: rejected", GetText(disabled));
        Assert.Contains("status: rejected", GetText(disabled));
        Assert.Contains("color: rejected", GetText(disabled));
        Assert.DoesNotContain("secret disabled-project details", GetText(disabled));

        taiga.EpicCreateStatusCode = System.Net.HttpStatusCode.Forbidden;
        taiga.EpicCreateErrorBody = "{\"detail\":\"secret epic permission details\"}";
        var forbidden = await Call("create_epic", new() { ["projectId"] = 123, ["subject"] = "Forbidden epic" });
        Assert.True(forbidden.IsError == true);
        Assert.Contains("403", GetText(forbidden));
        Assert.Contains("permission denied", GetText(forbidden), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret epic permission details", GetText(forbidden));

        taiga.EpicCreateStatusCode = System.Net.HttpStatusCode.Created;
        taiga.EpicCreateResponseBody = "{\"project\":123}";
        var malformed = await Call("create_epic", new() { ["projectId"] = 123, ["subject"] = "Malformed epic" });
        Assert.True(malformed.IsError == true);
        Assert.Contains("may already have applied", GetText(malformed));
        Assert.Equal(5, taiga.Requests.Count(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/epics"));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_UpdateEpic_BindsOptionalArgumentsAndReportsSafeFailures()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
            => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var updateEpic = Assert.Single(tools, tool => tool.Name == "update_epic");
        Assert.Equal(new[] { "epicId", "version" }, updateEpic.JsonSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));

        var memberPage = await Call("list_project_members", new() { ["projectId"] = 123 });
        Assert.False(memberPage.IsError == true, GetText(memberPage));
        var memberEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(memberPage));
        var memberUserId = memberEnvelope.GetProperty("items")[0].GetProperty("user_id").GetInt32();
        Assert.Equal(42, memberUserId);

        var commentOnly = await Call("update_epic", new()
        {
            ["epicId"] = 301,
            ["version"] = 4,
            ["comment"] = "Delivery complete."
        });
        Assert.False(commentOnly.IsError == true, GetText(commentOnly));
        var commentJson = JsonSerializer.Deserialize<JsonElement>(GetText(commentOnly));
        Assert.Equal(301, commentJson.GetProperty("id").GetInt32());
        Assert.Equal(5, commentJson.GetProperty("version").GetInt32());
        var commentBody = JsonSerializer.Deserialize<JsonElement>(GetLastEpicPatch(taiga).Body);
        AssertPatchProperties(commentBody, "comment", "version");
        Assert.Equal("Delivery complete.", commentBody.GetProperty("comment").GetString());

        var assigned = await Call("update_epic", new()
        {
            ["epicId"] = 301,
            ["version"] = 4,
            ["subject"] = "Assigned integration epic",
            ["description"] = "Updated content",
            ["assigned_to"] = memberUserId,
            ["tags"] = new[] { "search", "delivery" }
        });
        Assert.False(assigned.IsError == true, GetText(assigned));
        var assignedJson = JsonSerializer.Deserialize<JsonElement>(GetText(assigned));
        Assert.Equal("Updated integration epic", assignedJson.GetProperty("subject").GetString());
        Assert.Equal(memberUserId, assignedJson.GetProperty("assigned_to").GetInt32());
        var assignedBody = JsonSerializer.Deserialize<JsonElement>(GetLastEpicPatch(taiga).Body);
        AssertPatchProperties(assignedBody, "assigned_to", "description", "subject", "tags", "version");
        Assert.Equal(memberUserId, assignedBody.GetProperty("assigned_to").GetInt32());
        Assert.Equal("Assigned integration epic", assignedBody.GetProperty("subject").GetString());

        taiga.EpicUpdateResponseBody =
            """
            {"id":301,"ref":12,"project":123,"subject":"Assigned integration epic","description":"Updated content","status":7,"status_extra_info":{"name":"Ready"},"color":"#336699","tags":[["search","delivery"]],"version":6}
            """;
        var unassigned = await Call("update_epic", new()
        {
            ["epicId"] = 301,
            ["version"] = 5,
            ["clearFields"] = new[] { "assigned_to" }
        });
        Assert.False(unassigned.IsError == true, GetText(unassigned));
        var unassignedJson = JsonSerializer.Deserialize<JsonElement>(GetText(unassigned));
        Assert.False(unassignedJson.TryGetProperty("assigned_to", out _));
        var unassignedBody = JsonSerializer.Deserialize<JsonElement>(GetLastEpicPatch(taiga).Body);
        AssertPatchProperties(unassignedBody, "assigned_to", "version");
        Assert.Equal(JsonValueKind.Null, unassignedBody.GetProperty("assigned_to").ValueKind);

        var explicitNulls = await Call("update_epic", new()
        {
            ["epicId"] = 301,
            ["version"] = 4,
            ["status"] = 7,
            ["description"] = null,
            ["assigned_to"] = null,
            ["color"] = null,
            ["tags"] = Array.Empty<string>(),
            ["comment"] = null,
            ["clearFields"] = null
        });
        Assert.False(explicitNulls.IsError == true, GetText(explicitNulls));
        var explicitNullBody = JsonSerializer.Deserialize<JsonElement>(GetLastEpicPatch(taiga).Body);
        AssertPatchProperties(explicitNullBody, "status", "tags", "version");
        Assert.Equal(7, explicitNullBody.GetProperty("status").GetInt32());
        Assert.Empty(explicitNullBody.GetProperty("tags").EnumerateArray());
        Assert.False(explicitNullBody.TryGetProperty("assigned_to", out _));

        var patchCount = taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/epics/301");
        var missingVersion = await Call("update_epic", new() { ["epicId"] = 301, ["status"] = 7 });
        Assert.True(missingVersion.IsError);
        Assert.Equal(patchCount, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/epics/301"));

        taiga.EpicUpdateStatusCode = HttpStatusCode.Forbidden;
        var forbidden = await Call("update_epic", new() { ["epicId"] = 301, ["version"] = 4, ["status"] = 7 });
        Assert.True(forbidden.IsError);
        Assert.Contains("403", GetText(forbidden));
        Assert.Contains("permission denied", GetText(forbidden), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthetic epic update secret", GetText(forbidden));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    private static async Task RunScenarioAsync(
        Func<FakeTaigaHttpServer, IMcpClient, CancellationToken, Task> scenario,
        bool enableFakeWikiEditing = false)
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        Assert.True(File.Exists(serverAssembly), $"Expected the application assembly at {serverAssembly}");

        var settings = McpTestEnvironment.Create(taiga);
        if (enableFakeWikiEditing)
            settings["TAIGA__WIKIEDITVERIFIEDBASEURL"] = taiga.BaseUrl;
        await using var process = StrictMcpProcess.Start(
            "dotnet",
            [serverAssembly],
            settings,
            Path.GetDirectoryName(serverAssembly));
        using var protocolDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        await using (var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: protocolDeadline.Token))
        {
            await scenario(taiga, client, protocolDeadline.Token);
        }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
        Assert.NotEmpty(process.RawStdoutLines);
        foreach (var line in process.RawStdoutLines)
        {
            McpProtocolLineValidator.ValidateLine(line);
        }
    }

    [Fact]
    public async Task ProductionServer_ExplicitStdioTransport_PreservesMcpSessionAndSafeErrors()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start(
            "dotnet",
            [serverAssembly],
            McpTestEnvironment.Create(taiga, McpOptions.StdioTransport),
            Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Contains(tools, tool => tool.Name == "list_projects");

        var projects = await client.CallToolAsync(
            "list_projects",
            new Dictionary<string, object?> { ["page"] = 1 },
            cancellationToken: timeout.Token);
        Assert.False(projects.IsError == true, GetText(projects));
        Assert.Contains("Demo", GetText(projects));

        taiga.ProjectsStatusCode = HttpStatusCode.InternalServerError;
        var failed = await client.CallToolAsync(
            "list_projects",
            new Dictionary<string, object?> { ["page"] = 1 },
            cancellationToken: timeout.Token);
        Assert.True(failed.IsError);
        Assert.Contains("500", GetText(failed));
        Assert.DoesNotContain("synthetic", GetText(failed), StringComparison.OrdinalIgnoreCase);

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
        Assert.NotEmpty(process.RawStdoutLines);
    }

    [Fact]
    public void ChildSettingsRemoveInheritedOverridesWithoutChangingParent()
    {
        const string limit = "TAIGA__MAXATTACHMENTBYTES";
        var parentLimit = Environment.GetEnvironmentVariable(limit);
        var start = new System.Diagnostics.ProcessStartInfo();
        start.Environment[limit] = "1";
        start.Environment["TaIgA__Extra"] = "inherited";
        start.Environment["mCp__Transport"] = "http";
        start.Environment["MCP__PORT"] = "invalid";
        start.Environment["UNRELATED"] = "keep";
        McpTestEnvironment.Apply(start, new Dictionary<string, string> { ["TAIGA__USERNAME"] = "synthetic" });

        Assert.Equal("keep", start.Environment["UNRELATED"]);
        Assert.Equal("synthetic", start.Environment["TAIGA__USERNAME"]);
        Assert.False(start.Environment.ContainsKey(limit));
        Assert.False(start.Environment.ContainsKey("TaIgA__Extra"));
        Assert.False(start.Environment.ContainsKey("mCp__Transport"));
        Assert.False(start.Environment.ContainsKey("MCP__PORT"));
        Assert.Equal(parentLimit, Environment.GetEnvironmentVariable(limit));
    }

    [Fact]
    public async Task ProductionServer_HonorsExplicitChildAttachmentLimit()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var settings = McpTestEnvironment.Create(taiga);
        settings["TAIGA__MAXATTACHMENTBYTES"] = "1";
        var assembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [assembly], settings, Path.GetDirectoryName(assembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        var source = Path.Combine(Path.GetTempPath(), $"taiga-limit-{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(source, taiga.AttachmentDownloadResponseBody);
            var result = await client.CallToolAsync("upload_work_item_attachment", new Dictionary<string, object?>
            {
                ["kind"] = "issue",
                ["id"] = 42,
                ["projectId"] = 123,
                ["file"] = source
            }, cancellationToken: timeout.Token);
            Assert.True(result.IsError);
            Assert.Contains("maximum size of 1", GetText(result));
            Assert.Empty(taiga.Requests);
        }
        finally { File.Delete(source); }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_IssueAttachments_SupportsDownloadAndMutationTools()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        taiga.AttachmentDetailResponseBody =
            $$"""{"id":901,"project":123,"object_id":42,"name":"issue.bin","size":6,"url":"{{taiga.BaseUrl}}media/901.bin"}""";
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        foreach (var name in new[] { "list_work_item_attachments", "get_work_item_attachment", "download_work_item_attachment", "upload_work_item_attachment", "update_work_item_attachment", "delete_work_item_attachment" })
        {
            var tool = Assert.Single(tools, candidate => candidate.Name == name);
            Assert.Contains("issue", tool.JsonSchema.GetProperty("properties").GetProperty("kind").GetProperty("description").GetString());
        }

        async Task<JsonElement> Call(string name, Dictionary<string, object?> arguments)
        {
            arguments["kind"] = "issue";
            var result = await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);
            Assert.False(result.IsError == true, GetText(result));
            return JsonSerializer.Deserialize<JsonElement>(GetText(result));
        }

        var source = Path.Combine(Path.GetTempPath(), $"taiga-issue-upload-{Guid.NewGuid():N}.bin");
        var destination = Path.Combine(Path.GetTempPath(), $"taiga-issue-download-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(source, taiga.AttachmentDownloadResponseBody);
        try
        {
            var upload = await Call("upload_work_item_attachment", new() { ["id"] = 42, ["projectId"] = 123, ["file"] = source });
            Assert.Equal(901, upload.GetProperty("id").GetInt32());
            var download = await Call("download_work_item_attachment", new() { ["attachmentId"] = 901, ["destination"] = destination });
            Assert.Equal(6, download.GetProperty("bytes").GetInt64());
            Assert.Equal(taiga.AttachmentDownloadResponseBody, await File.ReadAllBytesAsync(destination));
            var update = await Call("update_work_item_attachment", new()
            {
                ["attachmentId"] = 901,
                ["fields"] = new Dictionary<string, object?> { ["order"] = 0, ["is_deprecated"] = false }
            });
            Assert.Equal(0, update.GetProperty("order").GetInt32());
            var delete = await Call("delete_work_item_attachment", new() { ["attachmentId"] = 901 });
            Assert.Equal("issue", delete.GetProperty("kind").GetString());
            Assert.True(delete.GetProperty("deleted").GetBoolean());

            var requests = taiga.Requests.Where(request => request.PathAndQuery.Contains("/issues/attachments", StringComparison.Ordinal)).ToArray();
            Assert.Equal(new[] { "POST", "GET", "PATCH", "DELETE" }, requests.Select(request => request.Method));
            Assert.All(requests, request => Assert.Equal("Bearer integration-token", request.Authorization));
            Assert.Equal("/api/v1/issues/attachments", requests[0].PathAndQuery);
            Assert.All(requests.Skip(1), request => Assert.Equal("/api/v1/issues/attachments/901", request.PathAndQuery));
        }
        finally
        {
            File.Delete(source);
            File.Delete(destination);
        }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_ListWorkItemAttachments_ListsEverySupportedKind()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var tool = Assert.Single(tools, candidate => candidate.Name == "list_work_item_attachments");
        Assert.Equal(
            new[] { "kind", "id", "projectId", "page" },
            tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));

        foreach (var kind in new[] { "epic", "user_story", "task", "issue" })
        {
            var result = await client.CallToolAsync(
                "list_work_item_attachments",
                new Dictionary<string, object?>
                {
                    ["kind"] = kind,
                    ["id"] = 42,
                    ["projectId"] = 123,
                    ["page"] = 2
                },
                cancellationToken: timeout.Token);

            Assert.False(result.IsError == true, GetText(result));
            var json = JsonSerializer.Deserialize<JsonElement>(GetText(result));
            Assert.Equal(2, json.GetProperty("page").GetInt32());
            Assert.Equal(901, json.GetProperty("items")[0].GetProperty("id").GetInt32());
            Assert.Equal("Attachment", json.GetProperty("items")[0].GetProperty("description").GetString());
        }

        Assert.Equal(
            new[]
            {
                "/api/v1/epics/attachments?object_id=42&project=123&page=2",
                "/api/v1/userstories/attachments?object_id=42&project=123&page=2",
                "/api/v1/tasks/attachments?object_id=42&project=123&page=2",
                "/api/v1/issues/attachments?object_id=42&project=123&page=2"
            },
            taiga.Requests
                .Where(request => request.Method == "GET" && request.PathAndQuery.Contains("/attachments?", StringComparison.Ordinal))
                .Select(request => request.PathAndQuery));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_GetWorkItemAttachment_InspectsEverySupportedKindWithoutDownloadOrParentReads()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var tool = Assert.Single(tools, candidate => candidate.Name == "get_work_item_attachment");
        Assert.Equal(
            new[] { "kind", "attachmentId" },
            tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));

        foreach (var kind in new[] { "epic", "user_story", "task", "issue" })
        {
            var result = await client.CallToolAsync(
                "get_work_item_attachment",
                new Dictionary<string, object?>
                {
                    ["kind"] = kind,
                    ["attachmentId"] = 901
                },
                cancellationToken: timeout.Token);

            Assert.False(result.IsError == true, GetText(result));
            var json = JsonSerializer.Deserialize<JsonElement>(GetText(result));
            Assert.Equal(901, json.GetProperty("id").GetInt32());
            Assert.Equal("résumé & 檔案.txt", json.GetProperty("name").GetString());
            Assert.Equal("https://files.example/901#token", json.GetProperty("url").GetString());
            Assert.False(json.TryGetProperty("preview_url", out _));
        }

        Assert.Equal(
            new[]
            {
                "/api/v1/epics/attachments/901",
                "/api/v1/userstories/attachments/901",
                "/api/v1/tasks/attachments/901",
                "/api/v1/issues/attachments/901"
            },
            taiga.Requests
                .Where(request => request.Method == "GET" && request.PathAndQuery.Contains("/attachments/901", StringComparison.Ordinal))
                .Select(request => request.PathAndQuery));
        Assert.DoesNotContain(taiga.Requests, request =>
            request.Method == "GET" &&
            (request.PathAndQuery.Contains("/epics/301", StringComparison.Ordinal) ||
             request.PathAndQuery.Contains("/userstories/102", StringComparison.Ordinal) ||
             request.PathAndQuery.Contains("/tasks/203", StringComparison.Ordinal) ||
             request.PathAndQuery.Contains("/media/", StringComparison.Ordinal) ||
             request.PathAndQuery.Contains("/_protected/", StringComparison.Ordinal)));

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_UploadWorkItemAttachment_BindsLocalFileAndReturnsReceipt()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var tool = Assert.Single(tools, candidate => candidate.Name == "upload_work_item_attachment");
        Assert.Equal(
            new[] { "kind", "id", "projectId", "file", "description" },
            tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            new[] { "kind", "id", "projectId", "file" },
            tool.JsonSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("absolute path", tool.Description, StringComparison.OrdinalIgnoreCase);

        var file = Path.Combine(Path.GetTempPath(), $"taiga-mcp-upload-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "mcp synthetic upload");
        try
        {
            var result = await client.CallToolAsync(
                "upload_work_item_attachment",
                new Dictionary<string, object?>
                {
                    ["kind"] = "task",
                    ["id"] = 42,
                    ["projectId"] = 123,
                    ["file"] = file,
                    ["description"] = "Uploaded"
                },
                cancellationToken: timeout.Token);

            Assert.False(result.IsError == true, GetText(result));
            var receipt = JsonSerializer.Deserialize<JsonElement>(GetText(result));
            Assert.Equal(901, receipt.GetProperty("id").GetInt32());
            Assert.Equal(123, receipt.GetProperty("project").GetInt32());
            Assert.Equal(42, receipt.GetProperty("object_id").GetInt32());

            var request = Assert.Single(taiga.Requests, candidate =>
                candidate.Method == "POST" && candidate.PathAndQuery == "/api/v1/tasks/attachments");
            Assert.Contains("name=object_id", request.Body, StringComparison.Ordinal);
            Assert.Contains("\r\n42\r\n", request.Body, StringComparison.Ordinal);
            Assert.Contains("name=project", request.Body, StringComparison.Ordinal);
            Assert.Contains("\r\n123\r\n", request.Body, StringComparison.Ordinal);
            Assert.Contains("name=description", request.Body, StringComparison.Ordinal);
            Assert.Contains("mcp synthetic upload", request.Body, StringComparison.Ordinal);
        }
        finally { File.Delete(file); }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_UpdateTask_CoversProgressAssignmentBlockingCommentsAndFailures()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using (var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token))
        {
            async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
                => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

            var initial = await Call("get_task", new() { ["taskId"] = 203 });
            Assert.False(initial.IsError == true);
            Assert.Equal(2, JsonSerializer.Deserialize<JsonElement>(GetText(initial)).GetProperty("version").GetInt32());

            var status = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 2,
                ["status"] = 11
            });
            Assert.False(status.IsError == true, GetText(status));
            Assert.Equal(3, JsonSerializer.Deserialize<JsonElement>(GetText(status)).GetProperty("version").GetInt32());
            AssertTaskPatch(taiga, ["status", "version"]);

            var assigned = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 3,
                ["assigned_to"] = 42
            });
            Assert.False(assigned.IsError == true, GetText(assigned));
            Assert.Equal(4, JsonSerializer.Deserialize<JsonElement>(GetText(assigned)).GetProperty("version").GetInt32());
            AssertTaskPatch(taiga, ["assigned_to", "version"]);

            var unassigned = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 4,
                ["clearFields"] = new[] { "assigned_to" }
            });
            Assert.False(unassigned.IsError == true, GetText(unassigned));
            var unassignedJson = JsonSerializer.Deserialize<JsonElement>(GetText(unassigned));
            Assert.Equal(5, unassignedJson.GetProperty("version").GetInt32());
            Assert.False(unassignedJson.TryGetProperty("assigned_to", out _));
            using (var unassignedBody = GetLastTaskPatchDocument(taiga))
            {
                AssertPatchProperties(unassignedBody.RootElement, "assigned_to", "version");
                Assert.Equal(JsonValueKind.Null, unassignedBody.RootElement.GetProperty("assigned_to").ValueKind);
            }

            var blocked = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 5,
                ["isBlocked"] = true,
                ["blockedNote"] = "Waiting for the dependency."
            });
            Assert.False(blocked.IsError == true, GetText(blocked));
            Assert.True(JsonSerializer.Deserialize<JsonElement>(GetText(blocked)).GetProperty("is_blocked").GetBoolean());
            AssertTaskPatch(taiga, ["blocked_note", "is_blocked", "version"]);

            var unblockedWithoutNote = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 6,
                ["isBlocked"] = false
            });
            Assert.False(unblockedWithoutNote.IsError == true, GetText(unblockedWithoutNote));
            var clearedByServer = JsonSerializer.Deserialize<JsonElement>(GetText(unblockedWithoutNote));
            Assert.False(clearedByServer.GetProperty("is_blocked").GetBoolean());
            Assert.Equal(string.Empty, clearedByServer.GetProperty("blocked_note").GetString());
            AssertTaskPatch(taiga, ["is_blocked", "version"]);

            var unblockedWithNonemptyNote = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 7,
                ["isBlocked"] = false,
                ["blockedNote"] = "This note cannot persist while unblocked."
            });
            Assert.False(unblockedWithNonemptyNote.IsError == true, GetText(unblockedWithNonemptyNote));
            var clearedNonemptyNote = JsonSerializer.Deserialize<JsonElement>(GetText(unblockedWithNonemptyNote));
            Assert.False(clearedNonemptyNote.GetProperty("is_blocked").GetBoolean());
            Assert.Equal(string.Empty, clearedNonemptyNote.GetProperty("blocked_note").GetString());
            using (var nonemptyNoteBody = GetLastTaskPatchDocument(taiga))
            {
                AssertPatchProperties(nonemptyNoteBody.RootElement, "blocked_note", "is_blocked", "version");
                Assert.Equal("This note cannot persist while unblocked.", nonemptyNoteBody.RootElement.GetProperty("blocked_note").GetString());
            }

            var comment = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 8,
                ["comment"] = "Dependency resolved."
            });
            Assert.False(comment.IsError == true, GetText(comment));
            Assert.Equal(9, JsonSerializer.Deserialize<JsonElement>(GetText(comment)).GetProperty("version").GetInt32());
            AssertTaskPatch(taiga, ["comment", "version"]);

            var emptyValues = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 9,
                ["description"] = string.Empty,
                ["tags"] = Array.Empty<string>()
            });
            Assert.False(emptyValues.IsError == true, GetText(emptyValues));
            var emptyJson = JsonSerializer.Deserialize<JsonElement>(GetText(emptyValues));
            Assert.Equal(10, emptyJson.GetProperty("version").GetInt32());
            Assert.Equal(string.Empty, emptyJson.GetProperty("description").GetString());
            Assert.Empty(emptyJson.GetProperty("tags").EnumerateArray());
            AssertTaskPatch(taiga, ["description", "tags", "version"]);

            var readBack = await Call("get_task", new() { ["taskId"] = 203 });
            Assert.False(readBack.IsError == true, GetText(readBack));
            var readBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(readBack));
            Assert.Equal(10, readBackJson.GetProperty("version").GetInt32());
            Assert.Equal(102, readBackJson.GetProperty("user_story").GetInt32());
            Assert.Equal(55, readBackJson.GetProperty("milestone").GetInt32());
            Assert.False(readBackJson.TryGetProperty("assigned_to", out _));

            var patchCount = taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203");
            var missingVersion = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["status"] = 11
            });
            Assert.True(missingVersion.IsError);
            Assert.Equal(patchCount, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203"));

            var invalidClear = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 10,
                ["clearFields"] = new[] { "blocked_note" }
            });
            Assert.True(invalidClear.IsError);
            Assert.Contains("unsupported field", GetText(invalidClear));
            Assert.Equal(patchCount, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203"));

            var stale = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 9,
                ["status"] = 11
            });
            Assert.True(stale.IsError);
            Assert.Contains("409", GetText(stale));
            Assert.Contains("conflict", GetText(stale), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(patchCount + 1, taiga.Requests.Count(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203"));

            taiga.TaskUpdateStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbidden = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 10,
                ["status"] = 11
            });
            Assert.True(forbidden.IsError);
            Assert.Contains("403", GetText(forbidden));
            Assert.Contains("permission denied", GetText(forbidden), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic task update secret", GetText(forbidden));

            taiga.TaskUpdateStatusCode = System.Net.HttpStatusCode.NotFound;
            var missingTask = await Call("update_task", new()
            {
                ["taskId"] = 203,
                ["version"] = 10,
                ["status"] = 11
            });
            Assert.True(missingTask.IsError);
            Assert.Contains("404", GetText(missingTask));
            Assert.Contains("resource not found", GetText(missingTask), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic task update secret", GetText(missingTask));
        }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_ResolvesTaskThenReadsAndUpdatesItsInternalId()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var serverAssembly = Path.Combine(AppContext.BaseDirectory, "TaigaMCP.dll");
        await using var process = StrictMcpProcess.Start("dotnet", [serverAssembly], McpTestEnvironment.Create(taiga), Path.GetDirectoryName(serverAssembly));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using (var client = await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token))
        {
            async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
                => await client.CallToolAsync(name, arguments, cancellationToken: timeout.Token);

            var resolved = await Call("resolve_work_item", new()
            {
                ["projectId"] = 123,
                ["kind"] = "task",
                ["ref"] = 42
            });
            Assert.False(resolved.IsError == true, GetText(resolved));
            var resolvedJson = JsonSerializer.Deserialize<JsonElement>(GetText(resolved));
            Assert.Equal("task", resolvedJson.GetProperty("kind").GetString());
            Assert.Equal(203, resolvedJson.GetProperty("id").GetInt32());
            Assert.Equal(42, resolvedJson.GetProperty("ref").GetInt32());

            var detail = await Call("get_task", new()
            {
                ["taskId"] = resolvedJson.GetProperty("id").GetInt32()
            });
            Assert.False(detail.IsError == true, GetText(detail));
            var detailJson = JsonSerializer.Deserialize<JsonElement>(GetText(detail));
            var version = detailJson.GetProperty("version").GetInt32();
            Assert.Equal(2, version);

            var update = await Call("update_task", new()
            {
                ["taskId"] = resolvedJson.GetProperty("id").GetInt32(),
                ["version"] = version,
                ["status"] = 11
            });
            Assert.False(update.IsError == true, GetText(update));
            Assert.Equal(3, JsonSerializer.Deserialize<JsonElement>(GetText(update)).GetProperty("version").GetInt32());

            using var patch = JsonDocument.Parse(
                taiga.Requests.Last(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203").Body);
            Assert.Equal(2, patch.RootElement.GetProperty("version").GetInt32());

            var byRefRequestsBeforeFailures = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.Contains("/by_ref?", StringComparison.Ordinal));
            var missing = await Call("resolve_work_item", new()
            {
                ["projectId"] = 999,
                ["kind"] = "task",
                ["ref"] = 42
            });
            Assert.True(missing.IsError);
            Assert.Contains("404", GetText(missing));
            Assert.Contains("resource not found", GetText(missing), StringComparison.OrdinalIgnoreCase);

            var invalidProject = await Call("resolve_work_item", new()
            {
                ["projectId"] = 0,
                ["kind"] = "task",
                ["ref"] = 42
            });
            Assert.True(invalidProject.IsError);
            var invalidKind = await Call("resolve_work_item", new()
            {
                ["projectId"] = 123,
                ["kind"] = "wrong_kind",
                ["ref"] = 42
            });
            Assert.True(invalidKind.IsError);
            var invalidRef = await Call("resolve_work_item", new()
            {
                ["projectId"] = 123,
                ["kind"] = "task",
                ["ref"] = 0
            });
            Assert.True(invalidRef.IsError);
            Assert.Equal(
                byRefRequestsBeforeFailures + 1,
                taiga.Requests.Count(request =>
                    request.Method == "GET" && request.PathAndQuery.Contains("/by_ref?", StringComparison.Ordinal)));
        }

        await process.DisposeAsync();
        await process.ValidationCompleted.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(process.ValidationFailure);
    }

    [Fact]
    public async Task ProductionServer_RejectsStartupStdoutContaminationInTemporaryCopy()
    {
        await using var taiga = FakeTaigaHttpServer.Start();
        var temporaryRoot = CreateTemporaryApplicationCopy();
        try
        {
            var copiedAssembly = Path.Combine(temporaryRoot, "TaigaMCP.dll");
            var launcher = Path.Combine(temporaryRoot, "contaminated.cmd");
            File.WriteAllText(
                launcher,
                $"@echo off\r\necho REVIEW: non-JSON stdout contamination\r\ndotnet \"{copiedAssembly}\"\r\n",
                System.Text.Encoding.ASCII);

            await using (var process = StrictMcpProcess.Start(
                "cmd.exe",
                ["/d", "/c", "call contaminated.cmd"],
                McpTestEnvironment.Create(taiga),
                temporaryRoot))
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                    await McpClientFactory.CreateAsync(process.Transport, cancellationToken: timeout.Token));

                await process.ValidationCompleted.WaitAsync(timeout.Token);
                Assert.True(
                    process.RawStdoutLines.Contains("REVIEW: non-JSON stdout contamination"),
                    $"stdout=[{string.Join(" | ", process.RawStdoutLines)}]; stderr=[{string.Join(" | ", process.StderrLines)}]; validation={process.ValidationFailure}");
                var failure = Assert.IsType<InvalidDataException>(process.ValidationFailure);
                Assert.Contains("not JSON", failure.Message);
            }
        }
        finally
        {
            await DeleteTemporaryApplicationCopyAsync(temporaryRoot);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain-text log line")]
    [InlineData("42")]
    public void ProtocolLineValidator_RejectsNonProtocolOutput(string line)
    {
        Assert.ThrowsAny<Exception>(() => McpProtocolLineValidator.ValidateLine(line));
    }

    private static string CreateTemporaryApplicationCopy()
    {
        var temporaryRoot = Path.Combine(Path.GetTempPath(), $"TaigaMCP-review-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryRoot);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            File.Copy(file, Path.Combine(temporaryRoot, Path.GetFileName(file)));
        }

        return temporaryRoot;
    }

    private static async Task DeleteTemporaryApplicationCopyAsync(string path)
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var fullPath = Path.GetFullPath(path);
        if (!fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Temporary application copy escaped the system temp directory.");

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(fullPath, recursive: true);
                return;
            }
            catch (Exception exception) when
                ((exception is IOException or UnauthorizedAccessException) && attempt < 19)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    private static string GetText(CallToolResult result)
        => Assert.Single(result.Content.OfType<TextContentBlock>()).Text;

    private static void AssertPatchProperties(JsonElement body, params string[] expectedNames)
    {
        var actualNames = body.EnumerateObject().Select(property => property.Name);
        Assert.Equal(
            expectedNames.OrderBy(name => name, StringComparer.Ordinal),
            actualNames.OrderBy(name => name, StringComparer.Ordinal));
    }

    private static RecordedTaigaRequest GetLastStoryPatch(FakeTaigaHttpServer taiga)
        => taiga.Requests.Last(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/userstories/102");

    private static RecordedTaigaRequest GetLastEpicPatch(FakeTaigaHttpServer taiga)
        => taiga.Requests.Last(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/epics/301");

    private static void AssertTaskPatch(FakeTaigaHttpServer taiga, string[] expectedNames)
    {
        using var body = GetLastTaskPatchDocument(taiga);
        AssertPatchProperties(body.RootElement, expectedNames);
    }

    private static JsonDocument GetLastTaskPatchDocument(FakeTaigaHttpServer taiga)
        => JsonDocument.Parse(taiga.Requests.Last(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203").Body);
}
