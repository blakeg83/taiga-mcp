using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public Task ProductionServer_IssueAndEpicFilters()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var issuePage = await client.CallToolAsync(
                "list_issues",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["statusIds"] = new[] { 1 },
                    ["includePageInfo"] = true
                },
                cancellationToken: token);
            Assert.False(issuePage.IsError == true);
            var page = JsonSerializer.Deserialize<JsonElement>(GetText(issuePage));
            Assert.Equal(JsonValueKind.Object, page.ValueKind);
            Assert.Equal(JsonValueKind.Array, page.GetProperty("items").ValueKind);
            Assert.True(page.TryGetProperty("total", out var total));
            Assert.Equal(JsonValueKind.Null, total.ValueKind);
            var issueRequest = taiga.Requests.Last(request => request.PathAndQuery.Contains("/api/v1/issues", StringComparison.Ordinal));
            Assert.Equal("/api/v1/issues?project=123&page=1&status=1", issueRequest.PathAndQuery);

            var epicPage = await client.CallToolAsync(
                "list_epics",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 3,
                    ["statusIds"] = new[] { 7 },
                    ["assignedTo"] = 42,
                    ["tags"] = new[] { "a&b" },
                    ["query"] = "fix & revisión",
                    ["includeClosed"] = true
                },
                cancellationToken: token);
            Assert.False(epicPage.IsError == true);
            var epicEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(epicPage));
            Assert.Equal(JsonValueKind.Object, epicEnvelope.ValueKind);
            Assert.Equal(3, epicEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(301, epicEnvelope.GetProperty("items")[0].GetProperty("id").GetInt32());
            Assert.Equal("#336699", epicEnvelope.GetProperty("items")[0].GetProperty("color").GetString());
            var epicRequest = taiga.Requests.Last(request => request.PathAndQuery.Contains("/api/v1/epics", StringComparison.Ordinal));
            Assert.Equal(
                "/api/v1/epics?project=123&page=3&status=7&assigned_to=42&tags=a%26b&q=fix%20%26%20revisi%C3%B3n",
                epicRequest.PathAndQuery);
        });

    [Fact]
    public Task ProductionServer_EpicStatusMetadata()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var omittedEpicStatusPage = await client.CallToolAsync(
                "list_epic_statuses",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.False(omittedEpicStatusPage.IsError == true, GetText(omittedEpicStatusPage));
            var omittedEpicStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(omittedEpicStatusPage));
            Assert.Equal(1, omittedEpicStatusEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(3, omittedEpicStatusEnvelope.GetProperty("items").GetArrayLength());
            Assert.Equal(JsonValueKind.Number, omittedEpicStatusEnvelope.GetProperty("total").ValueKind);
            Assert.False(omittedEpicStatusEnvelope.GetProperty("items")[0].TryGetProperty("is_archived", out _));
            Assert.False(omittedEpicStatusEnvelope.GetProperty("items")[0].TryGetProperty("wip_limit", out _));
            var omittedEpicStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epic-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/epic-statuses?project=123&page=1", omittedEpicStatusRequest.PathAndQuery);

            var epicStatusPage = await client.CallToolAsync(
                "list_epic_statuses",
                new Dictionary<string, object?>
                {
                    ["projectId"] = 123,
                    ["page"] = 2
                },
                cancellationToken: token);
            Assert.False(epicStatusPage.IsError == true, GetText(epicStatusPage));
            var epicStatusEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(epicStatusPage));
            Assert.Equal(2, epicStatusEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(3, epicStatusEnvelope.GetProperty("total").GetInt32());
            Assert.Equal(3, epicStatusEnvelope.GetProperty("next_page").GetInt32());
            Assert.True(epicStatusEnvelope.GetProperty("has_more").GetBoolean());
            var epicStatuses = epicStatusEnvelope.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, epicStatuses.Length);
            Assert.Equal("Terminé", epicStatuses[1].GetProperty("name").GetString());
            Assert.True(epicStatuses[1].GetProperty("is_closed").GetBoolean());
            Assert.False(epicStatuses[1].TryGetProperty("is_archived", out _));
            Assert.False(epicStatuses[1].TryGetProperty("wip_limit", out _));
            var returnedOpenEpicStatusId = epicStatuses[0].GetProperty("id").GetInt32();
            var returnedClosedEpicStatusId = epicStatuses[1].GetProperty("id").GetInt32();
            Assert.Equal(7, returnedOpenEpicStatusId);
            Assert.Equal(8, returnedClosedEpicStatusId);
            var epicStatusRequest = taiga.Requests.Last(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epic-statuses?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/epic-statuses?project=123&page=2", epicStatusRequest.PathAndQuery);

            taiga.EpicStatusStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenEpicStatuses = await client.CallToolAsync(
                "list_epic_statuses",
                new Dictionary<string, object?> { ["projectId"] = 123 },
                cancellationToken: token);
            Assert.True(forbiddenEpicStatuses.IsError == true);
            Assert.Contains("403", GetText(forbiddenEpicStatuses));
            Assert.Contains("permission denied", GetText(forbiddenEpicStatuses), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic epic status secret", GetText(forbiddenEpicStatuses));
            taiga.EpicStatusStatusCode = System.Net.HttpStatusCode.OK;
        });

    [Fact]
    public Task ProductionServer_EpicRelationships()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var epicDetail = await client.CallToolAsync(
                "get_epic",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.False(epicDetail.IsError == true);
            var epicDetailJson = JsonSerializer.Deserialize<JsonElement>(GetText(epicDetail));
            Assert.Equal(301, epicDetailJson.GetProperty("id").GetInt32());
            Assert.Equal("**Acceptance:** preserve Markdown and Unicode — ✓", epicDetailJson.GetProperty("description").GetString());
            Assert.Equal(4, epicDetailJson.GetProperty("version").GetInt32());
            Assert.Equal(3, epicDetailJson.GetProperty("user_stories_counts").GetProperty("total").GetInt32());
            Assert.False(epicDetailJson.TryGetProperty("assigned_to", out _));
            var epicDetailRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "GET" && request.PathAndQuery == "/api/v1/epics/301");
            Assert.Equal("Bearer integration-token", epicDetailRequest.Authorization);
            Assert.DoesNotContain(taiga.Requests, request => request.PathAndQuery.Contains("related_userstories", StringComparison.Ordinal));

            var linked = await client.CallToolAsync(
                "link_user_story_to_epic",
                new Dictionary<string, object?>
                {
                    ["epicId"] = 301,
                    ["userStoryId"] = 102,
                    ["order"] = 9001
                },
                cancellationToken: token);
            Assert.False(linked.IsError == true, GetText(linked));
            var linkedJson = JsonSerializer.Deserialize<JsonElement>(GetText(linked));
            Assert.Equal(301, linkedJson.GetProperty("epic_id").GetInt32());
            Assert.Equal(102, linkedJson.GetProperty("user_story_id").GetInt32());
            Assert.Equal(9001, linkedJson.GetProperty("order").GetInt64());
            Assert.True(linkedJson.GetProperty("created").GetBoolean());
            var linkPost = Assert.Single(taiga.Requests, request =>
                request.Method == "POST" && request.PathAndQuery == "/api/v1/epics/301/related_userstories");
            using (var linkBody = JsonDocument.Parse(linkPost.Body))
            {
                Assert.Equal(301, linkBody.RootElement.GetProperty("epic").GetInt32());
                Assert.Equal(102, linkBody.RootElement.GetProperty("user_story").GetInt32());
                Assert.Equal(9001, linkBody.RootElement.GetProperty("order").GetInt64());
            }

            var repeatedLink = await client.CallToolAsync(
                "link_user_story_to_epic",
                new Dictionary<string, object?>
                {
                    ["epicId"] = 301,
                    ["userStoryId"] = 102
                },
                cancellationToken: token);
            Assert.False(repeatedLink.IsError == true, GetText(repeatedLink));
            var repeatedLinkJson = JsonSerializer.Deserialize<JsonElement>(GetText(repeatedLink));
            Assert.Equal(9001, repeatedLinkJson.GetProperty("order").GetInt64());
            Assert.False(repeatedLinkJson.GetProperty("created").GetBoolean());
            Assert.DoesNotContain(taiga.Requests, request =>
                request.Method == "POST" && request.PathAndQuery == "/api/v1/epics/301/related_userstories" &&
                request.Body == "{\"epic\":301,\"user_story\":102}");

            var relationshipListRequestsBefore = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epics/301/related_userstories?", StringComparison.Ordinal));
            var storyDetailRequestsBeforeRelationshipList = taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery == "/api/v1/userstories/102");
            var relationshipPage = await client.CallToolAsync(
                "list_epic_user_stories",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.False(relationshipPage.IsError == true, GetText(relationshipPage));
            var relationshipEnvelope = JsonSerializer.Deserialize<JsonElement>(GetText(relationshipPage));
            Assert.Equal(1, relationshipEnvelope.GetProperty("page").GetInt32());
            Assert.Equal(1, relationshipEnvelope.GetProperty("total").GetInt32());
            Assert.False(relationshipEnvelope.GetProperty("has_more").GetBoolean());
            var relationship = Assert.Single(relationshipEnvelope.GetProperty("items").EnumerateArray());
            Assert.Equal(301, relationship.GetProperty("epic_id").GetInt32());
            Assert.Equal(102, relationship.GetProperty("user_story_id").GetInt32());
            Assert.Equal(9001, relationship.GetProperty("order").GetInt64());
            Assert.False(relationship.TryGetProperty("created", out _));
            var relationshipListRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epics/301/related_userstories?", StringComparison.Ordinal));
            Assert.Equal("/api/v1/epics/301/related_userstories?page=1", relationshipListRequest.PathAndQuery);
            Assert.Equal(relationshipListRequestsBefore + 1, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery.StartsWith("/api/v1/epics/301/related_userstories?", StringComparison.Ordinal)));
            Assert.Equal(storyDetailRequestsBeforeRelationshipList, taiga.Requests.Count(request =>
                request.Method == "GET" && request.PathAndQuery == "/api/v1/userstories/102"));

            var selectedStory = await client.CallToolAsync(
                "get_user_story",
                new Dictionary<string, object?> { ["userStoryId"] = relationship.GetProperty("user_story_id").GetInt32() },
                cancellationToken: token);
            Assert.False(selectedStory.IsError == true, GetText(selectedStory));
            Assert.Equal(102, JsonSerializer.Deserialize<JsonElement>(GetText(selectedStory)).GetProperty("id").GetInt32());

            var unlinked = await client.CallToolAsync(
                "unlink_user_story_from_epic",
                new Dictionary<string, object?>
                {
                    ["epicId"] = 301,
                    ["userStoryId"] = 102
                },
                cancellationToken: token);
            Assert.False(unlinked.IsError == true, GetText(unlinked));
            var unlinkJson = JsonSerializer.Deserialize<JsonElement>(GetText(unlinked));
            Assert.Equal(301, unlinkJson.GetProperty("epic_id").GetInt32());
            Assert.Equal(102, unlinkJson.GetProperty("user_story_id").GetInt32());
            Assert.True(unlinkJson.GetProperty("removed").GetBoolean());
            var unlinkRequest = Assert.Single(taiga.Requests, request =>
                request.Method == "DELETE" && request.PathAndQuery == "/api/v1/epics/301/related_userstories/102");
            Assert.Equal(string.Empty, unlinkRequest.Body);
            Assert.DoesNotContain(taiga.Requests, request =>
                request.Method is "PATCH" or "DELETE" &&
                (request.PathAndQuery == "/api/v1/epics/301" || request.PathAndQuery == "/api/v1/userstories/102"));

            var relationshipPageAfterUnlink = await client.CallToolAsync(
                "list_epic_user_stories",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.False(relationshipPageAfterUnlink.IsError == true, GetText(relationshipPageAfterUnlink));
            var relationshipEnvelopeAfterUnlink = JsonSerializer.Deserialize<JsonElement>(GetText(relationshipPageAfterUnlink));
            Assert.Empty(relationshipEnvelopeAfterUnlink.GetProperty("items").EnumerateArray());
            Assert.Equal(0, relationshipEnvelopeAfterUnlink.GetProperty("total").GetInt32());

            var repeatedUnlink = await client.CallToolAsync(
                "unlink_user_story_from_epic",
                new Dictionary<string, object?> { ["epicId"] = 301, ["userStoryId"] = 102 },
                cancellationToken: token);
            Assert.True(repeatedUnlink.IsError == true);
            Assert.Contains("404", GetText(repeatedUnlink));
            Assert.Contains("resource not found", GetText(repeatedUnlink), StringComparison.OrdinalIgnoreCase);

            taiga.EpicStoryUnlinkStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenUnlink = await client.CallToolAsync(
                "unlink_user_story_from_epic",
                new Dictionary<string, object?> { ["epicId"] = 301, ["userStoryId"] = 102 },
                cancellationToken: token);
            Assert.True(forbiddenUnlink.IsError == true);
            Assert.Contains("403", GetText(forbiddenUnlink));
            Assert.Contains("permission denied", GetText(forbiddenUnlink), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic unlink secret", GetText(forbiddenUnlink));
            taiga.EpicStoryUnlinkStatusCode = System.Net.HttpStatusCode.NoContent;

            taiga.EpicStoryListStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenRelationshipList = await client.CallToolAsync(
                "list_epic_user_stories",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.True(forbiddenRelationshipList.IsError == true);
            Assert.Contains("403", GetText(forbiddenRelationshipList));
            Assert.Contains("permission denied", GetText(forbiddenRelationshipList), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic relationship list secret", GetText(forbiddenRelationshipList));
            taiga.EpicStoryListStatusCode = System.Net.HttpStatusCode.OK;

            taiga.EpicDetailStatusCode = System.Net.HttpStatusCode.Forbidden;
            var forbiddenEpic = await client.CallToolAsync(
                "get_epic",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.True(forbiddenEpic.IsError == true);
            Assert.Contains("403", GetText(forbiddenEpic));
            Assert.Contains("permission denied", GetText(forbiddenEpic), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic epic detail secret", GetText(forbiddenEpic));

            taiga.EpicDetailStatusCode = System.Net.HttpStatusCode.NotFound;
            var missingEpic = await client.CallToolAsync(
                "get_epic",
                new Dictionary<string, object?> { ["epicId"] = 301 },
                cancellationToken: token);
            Assert.True(missingEpic.IsError == true);
            Assert.Contains("404", GetText(missingEpic));
            Assert.Contains("resource not found", GetText(missingEpic), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic epic detail secret", GetText(missingEpic));
        });
}
