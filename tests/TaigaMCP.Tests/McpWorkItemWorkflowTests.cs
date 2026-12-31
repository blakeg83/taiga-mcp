using System.Net;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public Task ProductionServer_AttachmentTransfersAndDeletes()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
                => await client.CallToolAsync(name, arguments, cancellationToken: token);

            taiga.AttachmentDetailResponseBody =
                $$"""{"id":901,"project":123,"object_id":42,"name":"upstream-name.bin","size":6,"url":"{{taiga.BaseUrl}}media/901.bin"}""";
            var downloadDestination = Path.Combine(Path.GetTempPath(), $"taiga-mcp-download-{Guid.NewGuid():N}.bin");
            try
            {
                var downloaded = await Call("download_work_item_attachment", new()
                {
                    ["kind"] = "task",
                    ["attachmentId"] = 901,
                    ["destination"] = downloadDestination
                });
                Assert.False(downloaded.IsError == true, GetText(downloaded));
                var downloadReceipt = JsonSerializer.Deserialize<JsonElement>(GetText(downloaded));
                Assert.Equal(Path.GetFullPath(downloadDestination), downloadReceipt.GetProperty("destination").GetString());
                Assert.Equal(taiga.AttachmentDownloadResponseBody.Length, downloadReceipt.GetProperty("bytes").GetInt64());
                Assert.Equal(taiga.AttachmentDownloadResponseBody, await File.ReadAllBytesAsync(downloadDestination));
                Assert.Contains(taiga.Requests, request =>
                    request.Method == "GET" &&
                    request.PathAndQuery == "/api/v1/tasks/attachments/901" &&
                    request.Authorization == "Bearer integration-token");
                Assert.Contains(taiga.Requests, request =>
                    request.Method == "GET" &&
                    request.PathAndQuery == "/api/v1/media/901.bin" &&
                    request.Authorization == "Bearer integration-token");
            }
            finally { File.Delete(downloadDestination); }

            var updatedAttachment = await Call("update_work_item_attachment", new()
            {
                ["kind"] = "task",
                ["attachmentId"] = 901,
                ["fields"] = new Dictionary<string, object?>
                {
                    ["description"] = string.Empty,
                    ["order"] = 0,
                    ["is_deprecated"] = false
                }
            });
            Assert.False(updatedAttachment.IsError == true, GetText(updatedAttachment));
            var updatedAttachmentJson = JsonSerializer.Deserialize<JsonElement>(GetText(updatedAttachment));
            Assert.Equal(901, updatedAttachmentJson.GetProperty("id").GetInt32());
            Assert.Equal(123, updatedAttachmentJson.GetProperty("project").GetInt32());
            Assert.Equal(0, updatedAttachmentJson.GetProperty("order").GetInt32());
            var updateRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/attachments/901");
            Assert.Equal("Bearer integration-token", updateRequest.Authorization);
            var updatePayload = JsonSerializer.Deserialize<JsonElement>(updateRequest.Body);
            Assert.Equal(string.Empty, updatePayload.GetProperty("description").GetString());
            Assert.Equal(0, updatePayload.GetProperty("order").GetInt32());
            Assert.False(updatePayload.GetProperty("is_deprecated").GetBoolean());
            Assert.False(updatePayload.TryGetProperty("version", out _));
            Assert.False(updatePayload.TryGetProperty("attached_file", out _));

            var deletionRoutes = new[]
            {
                (Kind: "epic", Path: "/api/v1/epics/attachments/901"),
                (Kind: "user_story", Path: "/api/v1/userstories/attachments/901"),
                (Kind: "task", Path: "/api/v1/tasks/attachments/901")
            };
            foreach (var (kind, path) in deletionRoutes)
            {
                var deletedAttachment = await Call("delete_work_item_attachment", new()
                {
                    ["kind"] = kind,
                    ["attachmentId"] = 901
                });
                Assert.False(deletedAttachment.IsError == true, GetText(deletedAttachment));
                var deletedAttachmentJson = JsonSerializer.Deserialize<JsonElement>(GetText(deletedAttachment));
                Assert.Equal(kind, deletedAttachmentJson.GetProperty("kind").GetString());
                Assert.Equal(901, deletedAttachmentJson.GetProperty("attachment_id").GetInt32());
                Assert.True(deletedAttachmentJson.GetProperty("deleted").GetBoolean());
                var deleteRequest = Assert.Single(taiga.Requests, request =>
                    request.Method == "DELETE" && request.PathAndQuery == path);
                Assert.Equal("Bearer integration-token", deleteRequest.Authorization);
                Assert.Empty(deleteRequest.Body);
            }

            var deletionFailures = new[]
            {
                (Status: HttpStatusCode.NotFound, Expected: "404", Category: "resource not found"),
                (Status: HttpStatusCode.Forbidden, Expected: "403", Category: "permission denied"),
                (Status: HttpStatusCode.OK, Expected: "unexpected HTTP 200", Category: "may already have applied")
            };
            foreach (var (status, expected, category) in deletionFailures)
            {
                taiga.AttachmentDeleteStatusCode = status;
                var beforeFailure = taiga.Requests.Count(request =>
                    request.Method == "DELETE" && request.PathAndQuery == "/api/v1/tasks/attachments/901");
                var failedDeletion = await Call("delete_work_item_attachment", new()
                {
                    ["kind"] = "task",
                    ["attachmentId"] = 901
                });

                Assert.True(failedDeletion.IsError);
                var errorText = GetText(failedDeletion);
                Assert.Contains(expected, errorText);
                Assert.Contains(category, errorText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("synthetic attachment deletion secret", errorText);
                Assert.Equal(beforeFailure + 1, taiga.Requests.Count(request =>
                    request.Method == "DELETE" && request.PathAndQuery == "/api/v1/tasks/attachments/901"));
            }
            taiga.AttachmentDeleteStatusCode = HttpStatusCode.NoContent;

            Assert.DoesNotContain(taiga.Requests, request =>
                request.Method == "DELETE" &&
                request.PathAndQuery is "/api/v1/tasks/204" or "/api/v1/userstories/102" or "/api/v1/epics/301");
        });

    [Fact]
    public Task ProductionServer_SprintFiltersAndErrors()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            async Task<CallToolResult> Call(string name, Dictionary<string, object?> arguments)
                => await client.CallToolAsync(name, arguments, cancellationToken: token);

            var sprintWithoutClosed = await Call("list_sprints", new() { ["projectId"] = 123 });
            Assert.False(sprintWithoutClosed.IsError == true, GetText(sprintWithoutClosed));
            var sprintWithoutClosedJson = JsonSerializer.Deserialize<JsonElement>(GetText(sprintWithoutClosed));
            Assert.Equal(55, sprintWithoutClosedJson.GetProperty("items")[0].GetProperty("id").GetInt32());
            Assert.Equal(2, sprintWithoutClosedJson.GetProperty("total").GetInt32());
            Assert.Equal(2, sprintWithoutClosedJson.GetProperty("next_page").GetInt32());
            Assert.True(sprintWithoutClosedJson.GetProperty("has_more").GetBoolean());
            var omittedClosedRequest = taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/milestones?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/milestones?project=123&page=1", omittedClosedRequest.PathAndQuery);

            var sprintWithNullClosed = await Call("list_sprints", new()
            {
                ["projectId"] = 123,
                ["page"] = 2,
                ["closed"] = null
            });
            Assert.False(sprintWithNullClosed.IsError == true, GetText(sprintWithNullClosed));
            Assert.Equal("/api/v1/milestones?project=123&page=2", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/milestones?", StringComparison.Ordinal)).PathAndQuery);

            var openSprints = await Call("list_sprints", new()
            {
                ["projectId"] = 123,
                ["page"] = 3,
                ["closed"] = false
            });
            Assert.False(openSprints.IsError == true, GetText(openSprints));
            Assert.Equal("/api/v1/milestones?project=123&page=3&closed=false", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/milestones?", StringComparison.Ordinal)).PathAndQuery);

            var closedSprints = await Call("list_sprints", new()
            {
                ["projectId"] = 123,
                ["page"] = 4,
                ["closed"] = true
            });
            Assert.False(closedSprints.IsError == true, GetText(closedSprints));
            Assert.Equal("/api/v1/milestones?project=123&page=4&closed=true", taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/milestones?", StringComparison.Ordinal)).PathAndQuery);

            var invalidSprint = await Call("list_sprints", new() { ["projectId"] = 0 });
            Assert.True(invalidSprint.IsError == true);
            Assert.Contains("projectId", GetText(invalidSprint));

            taiga.SprintStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenSprints = await Call("list_sprints", new() { ["projectId"] = 123 });
            Assert.True(forbiddenSprints.IsError == true);
            Assert.Contains("403", GetText(forbiddenSprints));
            Assert.Contains("permission denied", GetText(forbiddenSprints), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic sprint secret", GetText(forbiddenSprints));
            taiga.SprintStatusCode = System.Net.HttpStatusCode.OK;
        });

    [Fact]
    public Task ProductionServer_ResolutionByReference()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var expectedResolvedIds = new Dictionary<string, int>
            {
                ["issue"] = 42,
                ["user_story"] = 102,
                ["task"] = 203,
                ["epic"] = 301
            };
            var expectedRoutes = new Dictionary<string, string>
            {
                ["issue"] = "issues",
                ["user_story"] = "userstories",
                ["task"] = "tasks",
                ["epic"] = "epics"
            };
            foreach (var expected in expectedResolvedIds)
            {
                var resolved = await client.CallToolAsync(
                    "resolve_work_item",
                    new Dictionary<string, object?>
                    {
                        ["projectId"] = 123,
                        ["kind"] = expected.Key,
                        ["ref"] = 42
                    },
                    cancellationToken: token);
                Assert.False(resolved.IsError == true, GetText(resolved));
                var resolvedJson = JsonSerializer.Deserialize<JsonElement>(GetText(resolved));
                Assert.Equal(expected.Key, resolvedJson.GetProperty("kind").GetString());
                Assert.Equal(expected.Value, resolvedJson.GetProperty("id").GetInt32());
                Assert.Equal(42, resolvedJson.GetProperty("ref").GetInt32());
                Assert.Equal(123, resolvedJson.GetProperty("project").GetInt32());
                Assert.Contains(
                    taiga.Requests,
                    request => request.Method == "GET" &&
                               request.PathAndQuery == $"/api/v1/{expectedRoutes[expected.Key]}/by_ref?project=123&ref=42");
            }
        });

    [Fact]
    public Task ProductionServer_CommentAndHistoryPages()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var comments = await client.CallToolAsync(
                "list_work_item_comments",
                new Dictionary<string, object?>
                {
                    ["kind"] = "issue",
                    ["id"] = 42
                },
                cancellationToken: token);
            Assert.False(comments.IsError == true, GetText(comments));
            var commentEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(comments));
            Assert.Equal(1, commentEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(JsonValueKind.Array, commentEnvelope.GetProperty("items").ValueKind);
            Assert.Equal(0, commentEnvelope.GetProperty("total").GetInt32());
            Assert.False(commentEnvelope.GetProperty("has_more").GetBoolean());
            Assert.Equal(
                "/api/v1/history/issue/42?type=comment&page=1",
                taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal)).PathAndQuery);
            var commentRequestsAfterSuccess = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal));
            var invalidCommentId = await client.CallToolAsync(
                "list_work_item_comments",
                new Dictionary<string, object?> { ["kind"] = "issue", ["id"] = 0 },
                cancellationToken: token);
            Assert.True(invalidCommentId.IsError == true);
            Assert.Contains("id", GetText(invalidCommentId), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(commentRequestsAfterSuccess, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal)));

            var history = await client.CallToolAsync(
                "get_work_item_history",
                new Dictionary<string, object?>
                {
                    ["kind"] = "issue",
                    ["id"] = 42
                },
                cancellationToken: token);
            Assert.False(history.IsError == true, GetText(history));
            var historyEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(history));
            Assert.Equal(1, historyEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(JsonValueKind.Array, historyEnvelope.GetProperty("items").ValueKind);
            Assert.Equal(
                "/api/v1/history/issue/42?page=1",
                taiga.Requests.Last(request => request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal)).PathAndQuery);
            var historyRequestsAfterSuccess = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal));
            var invalidHistoryId = await client.CallToolAsync(
                "get_work_item_history",
                new Dictionary<string, object?> { ["kind"] = "issue", ["id"] = 0 },
                cancellationToken: token);
            Assert.True(invalidHistoryId.IsError == true);
            Assert.Contains("id", GetText(invalidHistoryId), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(historyRequestsAfterSuccess, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal)));
        });

    [Fact]
    public Task ProductionServer_ProjectsAndUpstreamFailures()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var result = await client.CallToolAsync(
                "list_projects",
                new Dictionary<string, object?>(),
                cancellationToken: token);
            Assert.False(result.IsError == true);
            var projects = JsonSerializer.Deserialize<JsonElement>(GetText(result));
            Assert.Equal(JsonValueKind.Array, projects.ValueKind);
            Assert.Equal(123, projects[0].GetProperty("id").GetInt32());

            var projectRequest = Assert.Single(taiga.Requests, request => request.PathAndQuery.StartsWith("/api/v1/projects", StringComparison.Ordinal));
            Assert.Equal("Bearer integration-token", projectRequest.Authorization);
            Assert.DoesNotContain("member=", projectRequest.PathAndQuery);
            Assert.Contains("page=1", projectRequest.PathAndQuery);

            var legacy = await client.CallToolAsync("list_projects", new Dictionary<string, object?> { ["member"] = "6" }, cancellationToken: token);
            Assert.False(legacy.IsError == true);
            Assert.Contains("member=6", taiga.Requests.Last().PathAndQuery);

            taiga.ProjectsStatusCode = System.Net.HttpStatusCode.InternalServerError;
            var failed = await client.CallToolAsync(
                "list_projects",
                new Dictionary<string, object?>(),
                cancellationToken: token);
            Assert.True(failed.IsError);
            Assert.Contains("500", GetText(failed));
            Assert.Contains("upstream failure", GetText(failed));
        });

    [Fact]
    public Task ProductionServer_MemberMetadataAndAssignment()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var memberPage = await client.CallToolAsync(
                "list_project_members",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.False(memberPage.IsError == true, GetText(memberPage));
            var memberEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(memberPage));
            Assert.Equal(JsonValueKind.Object, memberEnvelope.ValueKind);
            Assert.Equal(1, memberEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(3, memberEnvelope.GetProperty("total").GetInt32());
            Assert.Equal(2, memberEnvelope.GetProperty("next_page").GetInt32());
            Assert.True(memberEnvelope.GetProperty("has_more").GetBoolean());
            var members = memberEnvelope.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, members.Length);
            Assert.Equal(501, members[0].GetProperty("membership_id").GetInt32());
            Assert.Equal(42, members[0].GetProperty("user_id").GetInt32());
            Assert.False(members[0].TryGetProperty("email", out _));
            Assert.False(members[0].TryGetProperty("user_email", out _));
            Assert.Equal(43, members[1].GetProperty("user_id").GetInt32());
            Assert.False(members[1].GetProperty("is_user_active").GetBoolean());
            Assert.False(members[2].TryGetProperty("user_id", out _));
            Assert.Equal(8, members[2].GetProperty("role_id").GetInt32());
            var memberRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "GET" && request.PathAndQuery == "/api/v1/memberships?project=123&page=1");
            Assert.Equal("Bearer integration-token", memberRequest.Authorization);

            var explicitMemberPage = await client.CallToolAsync(
                "list_project_members",
                new Dictionary<string, object?> { ["projectId"] = 123, ["page"] = 4 },
                cancellationToken: token);
            Assert.False(explicitMemberPage.IsError == true, GetText(explicitMemberPage));
            var explicitMemberEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(explicitMemberPage));
            Assert.Equal(4, explicitMemberEnvelope.GetProperty("page").GetInt32());
            Assert.Single(taiga.Requests, request =>
                request.Method == "GET" && request.PathAndQuery == "/api/v1/memberships?project=123&page=4");

            var memberUserId = members[0].GetProperty("user_id").GetInt32();
            var membershipId = members[0].GetProperty("membership_id").GetInt32();
            var assignedFromMember = await client.CallToolAsync(
                "create_user_story",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Member-driven assignment",
                    ["assigned_to"] = memberUserId
                },
                cancellationToken: token);
            Assert.False(assignedFromMember.IsError == true, GetText(assignedFromMember));
            var assignedRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "POST" && request.PathAndQuery == "/api/v1/userstories" &&
                request.Body.Contains("Member-driven assignment", StringComparison.Ordinal));
            using (var assignedBody = JsonDocument.Parse(assignedRequest.Body))
            {
                Assert.Equal(memberUserId, assignedBody.RootElement.GetProperty("assigned_to").GetInt32());
                Assert.NotEqual(membershipId, assignedBody.RootElement.GetProperty("assigned_to").GetInt32());
            }

            var invalidMember = await client.CallToolAsync(
                "list_project_members",
                new Dictionary<string, object?> { ["projectId"] = 0 },
                cancellationToken: token);
            Assert.True(invalidMember.IsError == true);
            Assert.Contains("projectId", GetText(invalidMember));

            taiga.MembershipStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenMembers = await client.CallToolAsync(
                "list_project_members",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.True(forbiddenMembers.IsError == true);
            Assert.Contains("403", GetText(forbiddenMembers));
            Assert.Contains("permission denied", GetText(forbiddenMembers), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic membership secret", GetText(forbiddenMembers));
            taiga.MembershipStatusCode = System.Net.HttpStatusCode.OK;
        });

    [Fact]
    public Task ProductionServer_StoryMetadataAndDetails()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var storyPage = await client.CallToolAsync(
                "list_user_stories",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 2,
                    ["statusIds"] = new[] { 2, 3 },
                    ["assignedTo"] = 42,
                    ["backlogOnly"] = true,
                    ["tags"] = new[] { "a&b" },
                    ["query"] = "fix & revisión",
                    ["includeClosed"] = true,
                    ["includeArchived"] = true,
                    ["includePageInfo"] = true
                },
                cancellationToken: token);
            Assert.False(storyPage.IsError == true);
            var storyEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(storyPage));
            Assert.Equal(JsonValueKind.Object, storyEnvelope.ValueKind);
            Assert.Equal(2, storyEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(JsonValueKind.Array, storyEnvelope.GetProperty("items").ValueKind);
            Assert.False(storyEnvelope.GetProperty("items")[0].TryGetProperty("version", out _));
            var storyRequest = taiga.Requests.Last(request => request.PathAndQuery.Contains("/api/v1/userstories", StringComparison.Ordinal));
            Assert.Equal(
                "/api/v1/userstories?project=123&page=2&status=2%2C3&assigned_to=42&milestone__isnull=true&tags=a%26b&q=fix%20%26%20revisi%C3%B3n",
                storyRequest.PathAndQuery);

            var omittedStoryStatusPage = await client.CallToolAsync(
                "list_user_story_statuses",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.False(omittedStoryStatusPage.IsError == true, GetText(omittedStoryStatusPage));
            var omittedStoryStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(omittedStoryStatusPage));
            Assert.Equal(1, omittedStoryStatusEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(3, omittedStoryStatusEnvelope.GetProperty("items").GetArrayLength());
            var omittedStoryStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/userstory-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/userstory-statuses?project=123&page=1", omittedStoryStatusRequest.PathAndQuery);

            var storyStatusPage = await client.CallToolAsync(
                "list_user_story_statuses",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 2
                },
                cancellationToken: token);
            Assert.False(storyStatusPage.IsError == true, GetText(storyStatusPage));
            var storyStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(storyStatusPage));
            Assert.Equal(2, storyStatusEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(JsonValueKind.Null, storyStatusEnvelope.GetProperty("total").ValueKind);
            var storyStatuses = storyStatusEnvelope.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, storyStatuses.Length);
            Assert.Equal("Terminado", storyStatuses[1].GetProperty("name").GetString());
            Assert.True(storyStatuses[1].GetProperty("is_closed").GetBoolean());
            Assert.True(storyStatuses[2].GetProperty("is_archived").GetBoolean());
            var storyStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/userstory-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/userstory-statuses?project=123&page=2", storyStatusRequest.PathAndQuery);

            var invalidStoryStatusCall = await client.CallToolAsync(
                "list_user_story_statuses",
                new Dictionary<string, object?> { ["projectId"] = 0 },
                cancellationToken: token);
            Assert.True(invalidStoryStatusCall.IsError == true);
            Assert.Contains("positive", GetText(invalidStoryStatusCall), StringComparison.OrdinalIgnoreCase);

            var storyDetail = await client.CallToolAsync(
                "get_user_story",
                new Dictionary<string, object?> { ["userStoryId"] = 90 },
                cancellationToken: token);
            Assert.False(storyDetail.IsError == true);
            var detail = JsonSerializer.Deserialize<JsonElement>(GetText(storyDetail));
            Assert.Equal(90, detail.GetProperty("id").GetInt32());
            Assert.Equal(4, detail.GetProperty("version").GetInt32());
            Assert.Equal("**Ready**", detail.GetProperty("description").GetString());
            var storyDetailRequest = Assert.Single(taiga.Requests, request => request.PathAndQuery == "/api/v1/userstories/90");
            Assert.Equal("Bearer integration-token", storyDetailRequest.Authorization);
        });
}
