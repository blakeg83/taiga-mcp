using ModelContextProtocol;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public Task ProductionServer_DiscoveryAndAttachmentSchemas()
        => RunScenarioAsync(async (_, client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token);
            Assert.Equal(48, tools.Count);
            var expectedNames = new[]
            {
                "add_work_item_comment",
                "create_epic",
                "create_issue",
                "create_task",
                "create_user_story",
                "create_wiki_page",
                "delete_work_item_attachment",
                "download_work_item_attachment",
                "get_current_user",
                "get_epic",
                "get_issue",
                "get_task",
                "get_user_story",
                "get_wiki_page",
                "get_work_item_attachment",
                "get_work_item_history",
                "link_user_story_to_epic",
                "list_epic_statuses",
                "list_epic_user_stories",
                "list_epics",
                "list_issue_priorities",
                "list_issue_severities",
                "list_issue_statuses",
                "list_issue_types",
                "list_issues",
                "list_points",
                "list_project_members",
                "list_project_roles",
                "list_projects",
                "list_sprints",
                "list_task_statuses",
                "list_tasks",
                "list_user_stories",
                "list_user_story_statuses",
                "list_wiki_pages",
                "list_work_item_attachments",
                "list_work_item_comments",
                "resolve_project",
                "resolve_work_item",
                "set_user_story_estimates",
                "unlink_user_story_from_epic",
                "update_epic",
                "update_issue",
                "update_task",
                "update_user_story",
                "update_wiki_page",
                "update_work_item_attachment",
                "upload_work_item_attachment"
            };
            Assert.Equal(expectedNames, tools.Select(tool => tool.Name).OrderBy(name => name));

            var updateWorkItemAttachment = Assert.Single(tools, tool => tool.Name == "update_work_item_attachment");
            var updateAttachmentProperties = updateWorkItemAttachment.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId", "fields" }, updateAttachmentProperties);
            var updateAttachmentRequired = updateWorkItemAttachment.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString())
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId", "fields" }, updateAttachmentRequired);
            Assert.Contains("PATCH", updateWorkItemAttachment.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cancellationToken", updateAttachmentProperties);

            var deleteWorkItemAttachment = Assert.Single(tools, tool => tool.Name == "delete_work_item_attachment");
            var deleteProperties = deleteWorkItemAttachment.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId" }, deleteProperties);
            var deleteRequired = deleteWorkItemAttachment.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString())
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId" }, deleteRequired);
            Assert.Contains("204", deleteWorkItemAttachment.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cancellationToken", deleteProperties);

            var listWorkItemAttachments = Assert.Single(tools, tool => tool.Name == "list_work_item_attachments");
            var attachmentProperties = listWorkItemAttachments.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            Assert.Equal(new[] { "kind", "id", "projectId", "page" }, attachmentProperties);
            var attachmentRequired = listWorkItemAttachments.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString())
                .ToArray();
            Assert.Equal(new[] { "kind", "id", "projectId" }, attachmentRequired);
            Assert.Contains("one page", listWorkItemAttachments.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cancellationToken", attachmentProperties);

            var downloadWorkItemAttachment = Assert.Single(tools, tool => tool.Name == "download_work_item_attachment");
            var downloadProperties = downloadWorkItemAttachment.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId", "destination" }, downloadProperties);
            var downloadRequired = downloadWorkItemAttachment.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString())
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId", "destination" }, downloadRequired);
            Assert.Contains("never overwrites", downloadWorkItemAttachment.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cancellationToken", downloadProperties);

            var getWorkItemAttachment = Assert.Single(tools, tool => tool.Name == "get_work_item_attachment");
            var getAttachmentProperties = getWorkItemAttachment.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId" }, getAttachmentProperties);
            var getAttachmentRequired = getWorkItemAttachment.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString())
                .ToArray();
            Assert.Equal(new[] { "kind", "attachmentId" }, getAttachmentRequired);
            Assert.Contains("metadata", getWorkItemAttachment.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cancellationToken", getAttachmentProperties);

            foreach (var tool in tools)
                Assert.DoesNotContain("cancellationToken", tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        });

    [Fact]
    public Task ProductionServer_ProjectAndListSchemas()
        => RunScenarioAsync(async (_, client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token);
            var listProjects = Assert.Single(tools, tool => tool.Name == "list_projects");
            var listProjectsSchema = listProjects.JsonSchema;
            Assert.Contains("member", listProjectsSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
            var listProjectsRequired = listProjectsSchema.TryGetProperty("required", out var required)
                ? required.EnumerateArray().Select(value => value.GetString()).ToArray()
                : [];
            Assert.DoesNotContain("member", listProjectsRequired);

            var listProjectMembers = Assert.Single(tools, tool => tool.Name == "list_project_members");
            var memberProperties = listProjectMembers.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "projectId", "page" }, memberProperties);
            var memberRequired = listProjectMembers.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, memberRequired);

            var listSprints = Assert.Single(tools, tool => tool.Name == "list_sprints");
            var sprintProperties = listSprints.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "projectId", "page", "closed" }, sprintProperties);
            var sprintRequired = listSprints.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, sprintRequired);

            var listIssues = Assert.Single(tools, tool => tool.Name == "list_issues");
            Assert.Contains("projectId", listIssues.JsonSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
            var issueProperties = listIssues.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Contains("statusIds", issueProperties);
            Assert.Contains("assignedTo", issueProperties);
            Assert.Contains("typeId", issueProperties);
            Assert.Contains("priorityId", issueProperties);
            Assert.Contains("severityId", issueProperties);
            Assert.Contains("tags", issueProperties);
            Assert.Contains("query", issueProperties);
            Assert.Contains("includeClosed", issueProperties);
            Assert.Contains("includePageInfo", issueProperties);

            var listUserStories = Assert.Single(tools, tool => tool.Name == "list_user_stories");
            var storyProperties = listUserStories.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Contains("statusIds", storyProperties);
            Assert.Contains("assignedTo", storyProperties);
            Assert.Contains("milestoneId", storyProperties);
            Assert.Contains("backlogOnly", storyProperties);
            Assert.Contains("tags", storyProperties);
            Assert.Contains("query", storyProperties);
            Assert.Contains("includeClosed", storyProperties);
            Assert.Contains("includeArchived", storyProperties);
            Assert.Contains("includePageInfo", storyProperties);
            var storyRequired = listUserStories.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, storyRequired);

            var listUserStoryStatuses = Assert.Single(tools, tool => tool.Name == "list_user_story_statuses");
            var storyStatusProperties = listUserStoryStatuses.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "projectId", "page" }, storyStatusProperties);
            var storyStatusRequired = listUserStoryStatuses.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, storyStatusRequired);

            var listTaskStatuses = Assert.Single(tools, tool => tool.Name == "list_task_statuses");
            var taskStatusProperties = listTaskStatuses.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "projectId", "page" }, taskStatusProperties);
            var taskStatusRequired = listTaskStatuses.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, taskStatusRequired);
            Assert.DoesNotContain("isArchived", listTaskStatuses.Description, StringComparison.Ordinal);
            Assert.DoesNotContain("wip_limit", listTaskStatuses.Description, StringComparison.Ordinal);

            var listEpicStatuses = Assert.Single(tools, tool => tool.Name == "list_epic_statuses");
            var epicStatusProperties = listEpicStatuses.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "projectId", "page" }, epicStatusProperties);
            var epicStatusRequired = listEpicStatuses.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, epicStatusRequired);
            Assert.DoesNotContain("isArchived", listEpicStatuses.Description, StringComparison.Ordinal);
            Assert.DoesNotContain("wip_limit", listEpicStatuses.Description, StringComparison.Ordinal);

            var listEpicUserStories = Assert.Single(tools, tool => tool.Name == "list_epic_user_stories");
            var epicStoryProperties = listEpicUserStories.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "epicId", "page" }, epicStoryProperties);
            var epicStoryRequired = listEpicUserStories.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "epicId" }, epicStoryRequired);
            Assert.Contains("one page", listEpicUserStories.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("get_user_story", listEpicUserStories.Description, StringComparison.Ordinal);
            Assert.DoesNotContain("created", listEpicUserStories.Description, StringComparison.OrdinalIgnoreCase);

            var unlinkUserStoryFromEpic = Assert.Single(tools, tool => tool.Name == "unlink_user_story_from_epic");
            var unlinkProperties = unlinkUserStoryFromEpic.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "epicId", "userStoryId" }, unlinkProperties);
            var unlinkRequired = unlinkUserStoryFromEpic.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "epicId", "userStoryId" }, unlinkRequired);
            Assert.Contains("204", unlinkUserStoryFromEpic.Description, StringComparison.Ordinal);
            Assert.Contains("404", unlinkUserStoryFromEpic.Description, StringComparison.Ordinal);

            var listTasks = Assert.Single(tools, tool => tool.Name == "list_tasks");
            var taskProperties = listTasks.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "projectId", "page", "userStoryId", "milestoneId", "statusIds", "assignedTo", "tags", "query", "includeClosed" },
                taskProperties);
            var taskRequired = listTasks.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, taskRequired);

            var listEpics = Assert.Single(tools, tool => tool.Name == "list_epics");
            var epicProperties = listEpics.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "projectId", "page", "statusIds", "assignedTo", "tags", "query", "includeClosed" },
                epicProperties);
            var epicRequired = listEpics.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId" }, epicRequired);
        });

    [Fact]
    public Task ProductionServer_DetailAndMutationSchemas()
        => RunScenarioAsync(async (_, client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token);
            var getUserStory = Assert.Single(tools, tool => tool.Name == "get_user_story");
            var getUserStoryProperties = getUserStory.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "userStoryId" }, getUserStoryProperties);
            var getUserStoryRequired = getUserStory.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "userStoryId" }, getUserStoryRequired);

            var getEpic = Assert.Single(tools, tool => tool.Name == "get_epic");
            var getEpicProperties = getEpic.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "epicId" }, getEpicProperties);
            var getEpicRequired = getEpic.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "epicId" }, getEpicRequired);

            var updateEpic = Assert.Single(tools, tool => tool.Name == "update_epic");
            var updateEpicProperties = updateEpic.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "epicId", "version", "subject", "description", "status", "assigned_to", "color", "tags", "comment", "clearFields" },
                updateEpicProperties);
            var updateEpicRequired = updateEpic.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "epicId", "version" }, updateEpicRequired);

            var linkUserStoryToEpic = Assert.Single(tools, tool => tool.Name == "link_user_story_to_epic");
            var linkProperties = linkUserStoryToEpic.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "epicId", "userStoryId", "order" }, linkProperties);
            var linkRequired = linkUserStoryToEpic.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "epicId", "userStoryId" }, linkRequired);

            var createEpic = Assert.Single(tools, tool => tool.Name == "create_epic");
            var createEpicProperties = createEpic.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "projectId", "subject", "description", "status", "assigned_to", "color", "tags" },
                createEpicProperties);
            var createEpicRequired = createEpic.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId", "subject" }, createEpicRequired);

            var getTask = Assert.Single(tools, tool => tool.Name == "get_task");
            var getTaskProperties = getTask.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "taskId" }, getTaskProperties);
            var getTaskRequired = getTask.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "taskId" }, getTaskRequired);

            var updateTask = Assert.Single(tools, tool => tool.Name == "update_task");
            var updateTaskProperties = updateTask.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "taskId", "version", "subject", "description", "status", "assigned_to", "tags", "isBlocked", "blockedNote", "comment", "clearFields" },
                updateTaskProperties);
            var updateTaskRequired = updateTask.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "taskId", "version" }, updateTaskRequired);

            var createTask = Assert.Single(tools, tool => tool.Name == "create_task");
            var createTaskProperties = createTask.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "projectId", "subject", "userStoryId", "milestoneId", "description", "status", "assigned_to", "tags" },
                createTaskProperties);
            var createTaskRequired = createTask.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId", "subject" }, createTaskRequired);

            var createUserStory = Assert.Single(tools, tool => tool.Name == "create_user_story");
            var createUserStoryProperties = createUserStory.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "projectId", "subject", "description", "status", "assigned_to", "tags", "milestoneId" },
                createUserStoryProperties);
            var createUserStoryRequired = createUserStory.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId", "subject" }, createUserStoryRequired);

            var updateUserStory = Assert.Single(tools, tool => tool.Name == "update_user_story");
            var updateUserStoryProperties = updateUserStory.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(
                new[] { "userStoryId", "version", "subject", "description", "status", "assigned_to", "tags", "milestoneId", "comment", "clearFields" },
                updateUserStoryProperties);
            var updateUserStoryRequired = updateUserStory.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "userStoryId", "version" }, updateUserStoryRequired);

            var updateIssue = Assert.Single(tools, tool => tool.Name == "update_issue");
            var updateProperties = updateIssue.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Contains("subject", updateProperties);
            Assert.Contains("clearFields", updateProperties);
            var updateRequired = updateIssue.JsonSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).ToArray();
            Assert.Contains("issueId", updateRequired);
            Assert.Contains("version", updateRequired);
            Assert.DoesNotContain("subject", updateRequired);

            var addWorkItemComment = Assert.Single(tools, tool => tool.Name == "add_work_item_comment");
            var commentProperties = addWorkItemComment.JsonSchema.GetProperty("properties").EnumerateObject().ToArray();
            Assert.Equal(new[] { "kind", "id", "version", "text" }, commentProperties.Select(property => property.Name));
            Assert.Equal(
                new[] { "issue", "user_story", "task", "epic" },
                commentProperties.Single(property => property.Name == "kind").Value.GetProperty("enum")
                    .EnumerateArray().Select(value => value.GetString()));
            var commentRequired = addWorkItemComment.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "kind", "id", "version", "text" }, commentRequired);

            var listWorkItemComments = Assert.Single(tools, tool => tool.Name == "list_work_item_comments");
            var listCommentProperties = listWorkItemComments.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "kind", "id", "page" }, listCommentProperties);
            var listCommentRequired = listWorkItemComments.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "kind", "id" }, listCommentRequired);
            Assert.Contains("opaque", listWorkItemComments.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("next_page", listWorkItemComments.Description, StringComparison.Ordinal);

            var getWorkItemHistory = Assert.Single(tools, tool => tool.Name == "get_work_item_history");
            var historyProperties = getWorkItemHistory.JsonSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "kind", "id", "page" }, historyProperties);
            var historyRequired = getWorkItemHistory.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "kind", "id" }, historyRequired);
            Assert.Contains("diff", getWorkItemHistory.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("comment_deleted", getWorkItemHistory.Description, StringComparison.Ordinal);

            var resolveWorkItem = Assert.Single(tools, tool => tool.Name == "resolve_work_item");
            var resolveProperties = resolveWorkItem.JsonSchema.GetProperty("properties").EnumerateObject().ToArray();
            Assert.Equal(new[] { "projectId", "kind", "ref" }, resolveProperties.Select(property => property.Name));
            Assert.Equal(
                new[] { "issue", "user_story", "task", "epic" },
                resolveProperties.Single(property => property.Name == "kind").Value.GetProperty("enum")
                    .EnumerateArray().Select(value => value.GetString()));
            var resolveRequired = resolveWorkItem.JsonSchema.GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).ToArray();
            Assert.Equal(new[] { "projectId", "kind", "ref" }, resolveRequired);
            Assert.DoesNotContain("cancellationToken", resolveProperties.Select(property => property.Name));
        });

    [Fact]
    public Task ProductionServer_BindingFailuresBeforeHttp()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            async Task<string> CallBoundaryAsync(string name, Dictionary<string, object?> arguments)
            {
                try
                {
                    var result = await client.CallToolAsync(
                        name,
                        arguments,
                        cancellationToken: token);
                    return result.IsError == true ? "error_result" : "success";
                }
                catch (McpException)
                {
                    return "mcp_exception";
                }
            }

            Assert.Equal("error_result", await CallBoundaryAsync("list_sprints", new Dictionary<string, object?>()));
            Assert.Equal("error_result", await CallBoundaryAsync("list_sprints", new Dictionary<string, object?> { ["projectId"] = null }));
            var resolverRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.Contains("/by_ref?", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("resolve_work_item", new Dictionary<string, object?>
            {
                ["projectId"] = 123,
                ["kind"] = "task"
            }));
            Assert.Equal("error_result", await CallBoundaryAsync("resolve_work_item", new Dictionary<string, object?>
            {
                ["projectId"] = 123,
                ["kind"] = "task",
                ["ref"] = null
            }));
            Assert.Equal(resolverRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.Contains("/by_ref?", StringComparison.Ordinal)));

            var commentRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("list_work_item_comments", new Dictionary<string, object?>
            {
                ["kind"] = "issue"
            }));
            Assert.Equal("error_result", await CallBoundaryAsync("list_work_item_comments", new Dictionary<string, object?>
            {
                ["kind"] = "issue",
                ["id"] = 42,
                ["page"] = null
            }));
            Assert.Equal(commentRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/history/", StringComparison.Ordinal)));

            var memberRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/memberships", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("list_project_members", new Dictionary<string, object?>()));
            Assert.Equal("error_result", await CallBoundaryAsync("list_project_members", new Dictionary<string, object?> { ["projectId"] = null }));
            Assert.Equal("error_result", await CallBoundaryAsync("list_project_members", new Dictionary<string, object?> { ["projectId"] = 123, ["page"] = null }));
            Assert.Equal(memberRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/memberships", StringComparison.Ordinal)));

            var epicStatusRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epic-statuses?", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("list_epic_statuses", new Dictionary<string, object?>()));
            Assert.Equal("error_result", await CallBoundaryAsync("list_epic_statuses", new Dictionary<string, object?> { ["projectId"] = null }));
            Assert.Equal("error_result", await CallBoundaryAsync("list_epic_statuses", new Dictionary<string, object?> { ["projectId"] = 123, ["page"] = null }));
            Assert.Equal(epicStatusRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epic-statuses?", StringComparison.Ordinal)));

            var statusRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/userstory-statuses?", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("list_user_story_statuses", new Dictionary<string, object?>()));
            Assert.Equal("error_result", await CallBoundaryAsync("list_user_story_statuses", new Dictionary<string, object?> { ["projectId"] = null }));
            Assert.Equal("error_result", await CallBoundaryAsync("list_user_story_statuses", new Dictionary<string, object?> { ["projectId"] = 123, ["page"] = null }));
            Assert.Equal(statusRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/userstory-statuses?", StringComparison.Ordinal)));

            var taskStatusRequestsBeforeBindingChecks = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/task-statuses?", StringComparison.Ordinal));
            Assert.Equal("error_result", await CallBoundaryAsync("list_task_statuses", new Dictionary<string, object?>()));
            Assert.Equal("error_result", await CallBoundaryAsync("list_task_statuses", new Dictionary<string, object?> { ["projectId"] = null }));
            Assert.Equal("error_result", await CallBoundaryAsync("list_task_statuses", new Dictionary<string, object?> { ["projectId"] = 123, ["page"] = null }));
            Assert.Equal(taskStatusRequestsBeforeBindingChecks, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/task-statuses?", StringComparison.Ordinal)));

            var missingUnlinkArgument = await client.CallToolAsync(
                "unlink_user_story_from_epic",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.True(missingUnlinkArgument.IsError == true);
            var nullUnlinkArgument = await client.CallToolAsync(
                "unlink_user_story_from_epic",
                new Dictionary<string, object?> { ["epicId"] = null, ["userStoryId"] = 102 },
                cancellationToken: token);
            Assert.True(nullUnlinkArgument.IsError == true);

            var missingRelationshipEpic = await client.CallToolAsync(
                "list_epic_user_stories",
                new Dictionary<string, object?>(),
                cancellationToken: token);
            Assert.True(missingRelationshipEpic.IsError == true);
            var nullRelationshipPage = await client.CallToolAsync(
                "list_epic_user_stories",
                new Dictionary<string, object?> { ["epicId"] = 301, ["page"] = null },
                cancellationToken: token);
            Assert.True(nullRelationshipPage.IsError == true);
            Assert.Empty(taiga.Requests);
        });
}
