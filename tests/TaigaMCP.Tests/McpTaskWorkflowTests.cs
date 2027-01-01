using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public Task ProductionServer_TaskStatusAndLifecycle()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var omittedTaskStatusPage = await client.CallToolAsync(
                "list_task_statuses",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.False(omittedTaskStatusPage.IsError == true, GetText(omittedTaskStatusPage));
            var omittedTaskStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(omittedTaskStatusPage));
            Assert.Equal(1, omittedTaskStatusEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(3, omittedTaskStatusEnvelope.GetProperty("items").GetArrayLength());
            Assert.False(omittedTaskStatusEnvelope.GetProperty("items")[0].TryGetProperty("is_archived", out _));
            Assert.False(omittedTaskStatusEnvelope.GetProperty("items")[0].TryGetProperty("wip_limit", out _));
            var omittedTaskStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/task-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/task-statuses?project=123&page=1", omittedTaskStatusRequest.PathAndQuery);

            var taskStatusPage = await client.CallToolAsync(
                "list_task_statuses",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 2
                },
                cancellationToken: token);
            Assert.False(taskStatusPage.IsError == true, GetText(taskStatusPage));
            var taskStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(taskStatusPage));
            Assert.Equal(2, taskStatusEnvelope.GetProperty("page").GetInt32());
            var taskStatuses = taskStatusEnvelope.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, taskStatuses.Length);
            Assert.Equal("Terminé", taskStatuses[1].GetProperty("name").GetString());
            Assert.True(taskStatuses[1].GetProperty("is_closed").GetBoolean());
            Assert.False(taskStatuses[1].TryGetProperty("is_archived", out _));
            Assert.False(taskStatuses[1].TryGetProperty("wip_limit", out _));
            var returnedOpenTaskStatusId = taskStatuses[0].GetProperty("id").GetInt32();
            var returnedClosedTaskStatusId = taskStatuses[1].GetProperty("id").GetInt32();
            var taskStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/task-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/task-statuses?project=123&page=2", taskStatusRequest.PathAndQuery);

            var taskPage = await client.CallToolAsync(
                "list_tasks",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 2,
                    ["userStoryId"] = 102,
                    ["milestoneId"] = 55,
                    ["statusIds"] = new[] { returnedOpenTaskStatusId },
                    ["assignedTo"] = 42,
                    ["tags"] = new[] { "a&b" },
                    ["query"] = "fix & revisión",
                    ["includeClosed"] = true
                },
                cancellationToken: token);
            Assert.False(taskPage.IsError == true);
            var taskEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(taskPage));
            Assert.Equal(JsonValueKind.Object, taskEnvelope.ValueKind);
            Assert.Equal(2, taskEnvelope.GetProperty("page").GetInt32());
            var task = Assert.Single(taskEnvelope.GetProperty("items").EnumerateArray());
            Assert.Equal(203, task.GetProperty("id").GetInt32());
            Assert.Equal(102, task.GetProperty("user_story").GetInt32());
            Assert.Equal(55, task.GetProperty("milestone").GetInt32());
            Assert.True(taskEnvelope.GetProperty("total").GetInt32() == 1);
            var taskRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/tasks?project=", StringComparison.Ordinal));
            Assert.Equal(
                $"/api/v1/tasks?project=123&page=2&status={returnedOpenTaskStatusId}&user_story=102&milestone=55&assigned_to=42&tags=a%26b&q=fix%20%26%20revisi%C3%B3n",
                taskRequest.PathAndQuery);
            Assert.Equal("Bearer integration-token", taskRequest.Authorization);

            var taskDetail = await client.CallToolAsync(
                "get_task",
                new Dictionary<string, object?> { ["taskId"] = 203 },
                cancellationToken: token);
            Assert.False(taskDetail.IsError == true);
            var taskDetailJson = JsonSerializer.Deserialize<JsonElement>(GetText(taskDetail));
            Assert.Equal(JsonValueKind.Object, taskDetailJson.ValueKind);
            Assert.Equal(203, taskDetailJson.GetProperty("id").GetInt32());
            Assert.Equal(17, taskDetailJson.GetProperty("ref").GetInt32());
            Assert.Equal(2, taskDetailJson.GetProperty("version").GetInt32());
            Assert.Equal("**Acceptance:** preserve Markdown and Unicode — ✓", taskDetailJson.GetProperty("description").GetString());
            var taskDetailRequest = Assert.Single(taiga.Requests, request => request.PathAndQuery == "/api/v1/tasks/203");
            Assert.Equal("Bearer integration-token", taskDetailRequest.Authorization);

            var updatedTask = await client.CallToolAsync(
                "update_task",
                new Dictionary<string, object?>
                {
                    ["taskId"] = 203,
                    ["version"] = 2,
                    ["status"] = returnedClosedTaskStatusId,
                    ["description"] = string.Empty,
                    ["tags"] = Array.Empty<string>(),
                    ["isBlocked"] = false,
                    ["blockedNote"] = string.Empty,
                    ["clearFields"] = null
                },
                cancellationToken: token);
            Assert.False(updatedTask.IsError == true, GetText(updatedTask));
            var updatedTaskJson = JsonSerializer.Deserialize<JsonElement>(GetText(updatedTask));
            Assert.Equal(3, updatedTaskJson.GetProperty("version").GetInt32());
            Assert.Equal(string.Empty, updatedTaskJson.GetProperty("description").GetString());
            Assert.Empty(updatedTaskJson.GetProperty("tags").EnumerateArray());
            Assert.False(updatedTaskJson.GetProperty("is_blocked").GetBoolean());
            using var updatedTaskBody = JsonDocument.Parse(
                taiga.Requests.Last(request => request.Method == "PATCH" && request.PathAndQuery == "/api/v1/tasks/203").Body);
            AssertPatchProperties(updatedTaskBody.RootElement, "blocked_note", "description", "is_blocked", "status", "tags", "version");
            Assert.Equal(returnedClosedTaskStatusId, updatedTaskBody.RootElement.GetProperty("status").GetInt32());
            Assert.Equal(2, updatedTaskBody.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(string.Empty, updatedTaskBody.RootElement.GetProperty("blocked_note").GetString());
            Assert.False(updatedTaskBody.RootElement.TryGetProperty("assigned_to", out _));

            var createdTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Integration child task",
                    ["userStoryId"] = 103,
                    ["description"] = "Acceptance: complete the saved-search endpoint.",
                    ["status"] = 11,
                    ["assigned_to"] = 42,
                    ["tags"] = new[] { "search" }
                },
                cancellationToken: token);
            Assert.False(createdTask.IsError == true, GetText(createdTask));
            var createdTaskJson = JsonSerializer.Deserialize<JsonElement>(GetText(createdTask));
            Assert.Equal(204, createdTaskJson.GetProperty("id").GetInt32());
            Assert.Equal(103, createdTaskJson.GetProperty("user_story").GetInt32());
            Assert.Equal(55, createdTaskJson.GetProperty("milestone").GetInt32());
            var parentRequest = Assert.Single(taiga.Requests, request => request.Method == "GET" && request.PathAndQuery == "/api/v1/userstories/103");
            Assert.Equal("Bearer integration-token", parentRequest.Authorization);
            var createTaskRequest = Assert.Single(taiga.Requests, request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks");
            using var createTaskBody = JsonDocument.Parse(createTaskRequest.Body);
            Assert.Equal(103, createTaskBody.RootElement.GetProperty("user_story").GetInt32());
            Assert.False(createTaskBody.RootElement.TryGetProperty("milestone", out _));

            var createdTaskReadBack = await client.CallToolAsync(
                "get_task",
                new Dictionary<string, object?> { ["taskId"] = 204 },
                cancellationToken: token);
            Assert.False(createdTaskReadBack.IsError == true);
            var createdTaskReadBackJson = JsonSerializer.Deserialize<JsonElement>(GetText(createdTaskReadBack));
            Assert.Equal(204, createdTaskReadBackJson.GetProperty("id").GetInt32());
            Assert.Equal(103, createdTaskReadBackJson.GetProperty("user_story").GetInt32());
            Assert.Equal(55, createdTaskReadBackJson.GetProperty("milestone").GetInt32());
            Assert.Equal(1, createdTaskReadBackJson.GetProperty("version").GetInt32());
            Assert.Single(taiga.Requests, request => request.Method == "GET" && request.PathAndQuery == "/api/v1/tasks/204");

            var standaloneTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Standalone task"
                },
                cancellationToken: token);
            Assert.False(standaloneTask.IsError == true);
            var standaloneTaskJson = JsonSerializer.Deserialize<JsonElement>(GetText(standaloneTask));
            Assert.Equal(205, standaloneTaskJson.GetProperty("id").GetInt32());
            Assert.False(standaloneTaskJson.TryGetProperty("user_story", out _));
            Assert.False(standaloneTaskJson.TryGetProperty("milestone", out _));
            using var standaloneTaskBody = JsonDocument.Parse(
                taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks").Body);
            Assert.Equal(
                new[] { "project", "subject" },
                standaloneTaskBody.RootElement.EnumerateObject().Select(property => property.Name).ToArray());

            var explicitTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Explicit task values",
                    ["userStoryId"] = null,
                    ["milestoneId"] = null,
                    ["description"] = "",
                    ["tags"] = Array.Empty<string>()
                },
                cancellationToken: token);
            Assert.False(explicitTask.IsError == true);
            using var explicitTaskBody = JsonDocument.Parse(
                taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks").Body);
            Assert.Equal("", explicitTaskBody.RootElement.GetProperty("description").GetString());
            Assert.Empty(explicitTaskBody.RootElement.GetProperty("tags").EnumerateArray());
            Assert.False(explicitTaskBody.RootElement.TryGetProperty("user_story", out _));
            Assert.False(explicitTaskBody.RootElement.TryGetProperty("milestone", out _));

            var sprintTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Standalone sprint task",
                    ["milestoneId"] = 55
                },
                cancellationToken: token);
            Assert.False(sprintTask.IsError == true);
            var sprintTaskJson = JsonSerializer.Deserialize<JsonElement>(GetText(sprintTask));
            Assert.Equal(55, sprintTaskJson.GetProperty("milestone").GetInt32());
            using var sprintTaskBody = JsonDocument.Parse(
                taiga.Requests.Last(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks").Body);
            Assert.Equal(55, sprintTaskBody.RootElement.GetProperty("milestone").GetInt32());

            var taskPostCount = taiga.Requests.Count(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks");
            var invalidTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = " "
                },
                cancellationToken: token);
            Assert.True(invalidTask.IsError);
            Assert.Contains("subject must not be blank", GetText(invalidTask));
            Assert.Equal(taskPostCount, taiga.Requests.Count(request => request.Method == "POST" && request.PathAndQuery == "/api/v1/tasks"));

            taiga.TaskCreateStatusCode = System.Net.HttpStatusCode.BadRequest;
            var failedTask = await client.CallToolAsync(
                "create_task",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["subject"] = "Server rejected task"
                },
                cancellationToken: token);
            Assert.True(failedTask.IsError);
            Assert.Contains("400", GetText(failedTask));
            Assert.Contains("status: rejected", GetText(failedTask));
            Assert.DoesNotContain("synthetic task secret", GetText(failedTask));
        });
}
