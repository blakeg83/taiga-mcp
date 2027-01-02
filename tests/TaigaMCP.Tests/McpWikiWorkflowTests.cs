using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
    [Fact]
    public Task ProductionServer_VerifiesTargetedWikiEditAndRejectsStaleProposal()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token);
            var tool = Assert.Single(tools, t => t.Name == "update_wiki_page");
            string[] parameters = ["projectId", "pageId", "version", "expectedContentHash", "oldText", "newText"];
            Assert.Equal(parameters, tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
            Assert.Equal(parameters, tool.JsonSchema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
            Assert.Contains("explicitly authorized", tool.Description);

            taiga.WikiPageResponse = WikiFixtures.Page(WikiFixtures.Laboratory);
            var read = await client.CallToolAsync("get_wiki_page", new Dictionary<string, object?>
            {
                ["projectId"] = 123,
                ["pageId"] = 42,
                ["view"] = "section",
                ["headingIndex"] = 2
            }, cancellationToken: token);
            Assert.False(read.IsError == true, GetText(read));
            var section = JsonSerializer.Deserialize<JsonElement>(GetText(read));
            Assert.Equal(WikiFixtures.Fuel, section.GetProperty("content").GetString());
            var proposal = new Dictionary<string, object?>
            {
                ["projectId"] = 123,
                ["pageId"] = 42,
                ["version"] = section.GetProperty("version").GetInt32(),
                ["expectedContentHash"] = section.GetProperty("content_hash").GetString(),
                ["oldText"] = "Reduce stored fuel",
                ["newText"] = "Lower the stored fuel"
            };
            var applied = await client.CallToolAsync(tool.Name, proposal, cancellationToken: token);
            Assert.False(applied.IsError == true, GetText(applied));
            var receipt = JsonSerializer.Deserialize<JsonElement>(GetText(applied));
            Assert.True(receipt.GetProperty("verified").GetBoolean());
            Assert.Equal("updated", receipt.GetProperty("operation").GetString());
            Assert.Equal(13, receipt.GetProperty("version").GetInt32());
            Assert.NotEqual(section.GetProperty("content_hash").GetString(), receipt.GetProperty("content_hash").GetString());
            var expected = WikiFixtures.Laboratory.Replace("Reduce stored fuel", "Lower the stored fuel");
            Assert.Equal(expected, JsonSerializer.Deserialize<JsonElement>(taiga.WikiPageResponse!)
                .GetProperty("content").GetString());

            // A separate scenario: a human changed D67 since this D66 proposal was prepared.
            var human = WikiFixtures.Page(WikiFixtures.Laboratory.Replace("Observation", "Recording"), 13);
            taiga.WikiPageResponse = human;
            var before = taiga.Requests.Count;
            var stale = await client.CallToolAsync(tool.Name, proposal, cancellationToken: token);
            Assert.True(stale.IsError);
            Assert.Contains("Current version is 13", GetText(stale));
            Assert.Equal("GET", Assert.Single(taiga.Requests.Skip(before)).Method);
            Assert.Equal(human, taiga.WikiPageResponse);
            Assert.Equal(12, proposal["version"]);
            Assert.Equal("Lower the stored fuel", proposal["newText"]);
        }, enableFakeWikiEditing: true);

    [Fact]
    public Task ProductionServer_CreatesAndVerifiesWikiPageOnlyOnce()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            taiga.WikiPageResponse = null;
            var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: token), t => t.Name == "create_wiki_page");
            Assert.Contains("State-changing", tool.Description);
            Assert.Equal(["projectId", "slug", "content"],
                tool.JsonSchema.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
            var args = new Dictionary<string, object?>
            {
                ["projectId"] = 123,
                ["slug"] = "lab",
                ["content"] = WikiFixtures.Laboratory
            };
            var created = await client.CallToolAsync(tool.Name, args, cancellationToken: token);
            Assert.False(created.IsError == true, GetText(created));
            var receipt = JsonSerializer.Deserialize<JsonElement>(GetText(created));
            Assert.Equal(42, receipt.GetProperty("id").GetInt32());
            Assert.True(receipt.GetProperty("verified").GetBoolean());
            Assert.False(receipt.TryGetProperty("content", out _));
            var duplicate = await client.CallToolAsync(tool.Name, args, cancellationToken: token);
            Assert.True(duplicate.IsError);
            Assert.Contains("already exists", GetText(duplicate));
            Assert.Single(taiga.Requests, r => r.Method == "POST" && r.PathAndQuery == WikiFixtures.Path);
            Assert.Equal(WikiFixtures.Laboratory, JsonSerializer.Deserialize<JsonElement>(taiga.WikiPageResponse!)
                .GetProperty("content").GetString());
        });

    [Fact]
    public Task ProductionServer_DesignReferenceSurvivesPublicationAndRename()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            async Task<JsonElement> CallAsync(string name, Dictionary<string, object?> arguments)
            {
                var result = await client.CallToolAsync(name, arguments, cancellationToken: token);
                Assert.False(result.IsError == true, GetText(result));
                return JsonSerializer.Deserialize<JsonElement>(GetText(result));
            }

            taiga.PersistStoryCreation = true;
            taiga.WikiPageResponse = WikiFixtures.Page(WikiFixtures.Laboratory, slug: "simulation-laboratory");
            var project = (await CallAsync("resolve_project", new() { ["slug"] = "demo-world" }))
                .GetProperty("project").GetInt32();
            var original = await CallAsync("get_wiki_page", new()
            {
                ["projectId"] = project,
                ["slug"] = "simulation-laboratory",
                ["view"] = "outline"
            });
            var pageId = original.GetProperty("id").GetInt32();
            var slug = original.GetProperty("slug").GetString();
            var description = $"""
                Compare branch observations. Verify the original remains unchanged.

                ## Design references

                - [Simulation Laboratory](https://taiga.example/project/demo-world/wiki/{slug})
                  Wiki page ID {pageId} · Decisions D66, D67
                """;
            var created = await CallAsync("create_user_story", new()
            {
                ["projectId"] = project,
                ["subject"] = "Compare observations",
                ["description"] = description
            });
            var story = await CallAsync("get_user_story", new() { ["userStoryId"] = created.GetProperty("id").GetInt32() });
            Assert.Equal(description, story.GetProperty("description").GetString());
            Assert.Equal(project, story.GetProperty("project").GetInt32());

            taiga.WikiPageResponse = WikiFixtures.Page(WikiFixtures.Laboratory, slug: "lab", version: 13);
            var current = await CallAsync("get_wiki_page", new()
            {
                ["projectId"] = project,
                ["pageId"] = pageId,
                ["view"] = "outline"
            });
            Assert.Equal("lab", current.GetProperty("slug").GetString());
            Assert.Equal(pageId, current.GetProperty("id").GetInt32());
            var decision = Assert.Single(current.GetProperty("headings").EnumerateArray(),
                h => h.GetProperty("title").GetString()!.StartsWith("D67 ", StringComparison.Ordinal));
            var context = await CallAsync("get_wiki_page", new()
            {
                ["projectId"] = project,
                ["pageId"] = pageId,
                ["view"] = "section",
                ["headingIndex"] = decision.GetProperty("index").GetInt32(),
                ["expectedVersion"] = current.GetProperty("version").GetInt32()
            });
            Assert.Equal(WikiFixtures.Observation, context.GetProperty("content").GetString());
            Assert.Equal(original.GetProperty("content_hash").GetString(), context.GetProperty("content_hash").GetString());
            Assert.All(taiga.Requests.Where(r => r.PathAndQuery.StartsWith(WikiFixtures.Path, StringComparison.Ordinal)),
                request => Assert.Equal("GET", request.Method));
        });

    [Fact]
    public Task ProductionServer_DiscoverAndReadSelectedWikiDecisions()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            taiga.WikiPageResponse = WikiFixtures.Page(WikiFixtures.Laboratory);
            var args = new Dictionary<string, object?> { ["projectId"] = 123, ["pageId"] = 42, ["view"] = "outline" };
            async Task<JsonElement> ReadAsync()
            {
                var result = await client.CallToolAsync("get_wiki_page", args, cancellationToken: token);
                Assert.False(result.IsError == true, GetText(result));
                return JsonSerializer.Deserialize<JsonElement>(GetText(result));
            }

            var outline = await ReadAsync();
            Assert.False(outline.TryGetProperty("content", out _));
            var headings = outline.GetProperty("headings");
            Assert.Equal(5, headings.GetArrayLength());
            Assert.Equal("D67 — Observation", headings[2].GetProperty("title").GetString());
            Assert.Equal(1, headings[2].GetProperty("parent_index").GetInt32());
            args["expectedVersion"] = outline.GetProperty("version").GetInt32();
            args["view"] = "section";
            args["headingIndex"] = headings[2].GetProperty("index").GetInt32();
            var observation = await ReadAsync();
            Assert.Equal("section", observation.GetProperty("view").GetString());
            Assert.Equal(WikiFixtures.Observation, observation.GetProperty("content").GetString());
            Assert.Equal(outline.GetProperty("content_hash").GetString(), observation.GetProperty("content_hash").GetString());
            Assert.False(observation.GetProperty("partial").GetBoolean());
            Assert.False(observation.GetProperty("is_complete_page").GetBoolean());
            Assert.DoesNotContain("D66", observation.GetRawText());
            Assert.DoesNotContain("World Forge", observation.GetRawText());

            args.Remove("headingIndex");
            args["heading"] = headings[1].GetProperty("title").GetString();
            var fuel = await ReadAsync();
            Assert.Equal(WikiFixtures.Fuel, fuel.GetProperty("content").GetString());
            args["limit"] = 20;
            var first = await ReadAsync();
            Assert.True(first.GetProperty("partial").GetBoolean());
            args["offset"] = first.GetProperty("next_offset").GetInt32();
            taiga.WikiPageResponse = WikiFixtures.Page("changed", version: 13);
            var changed = await client.CallToolAsync("get_wiki_page", args, cancellationToken: token);
            Assert.True(changed.IsError);
            Assert.Contains("version conflict", GetText(changed));
        });

    [Fact]
    public Task ProductionServer_WikiReadContracts()
        => RunScenarioAsync(async (taiga, client, token) =>
        {
            var tools = await client.ListToolsAsync(cancellationToken: token);
            foreach (var name in new[] { "list_wiki_pages", "get_wiki_page" })
            {
                var schema = Assert.Single(tools, tool => tool.Name == name).JsonSchema;
                Assert.Equal(["projectId"], schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
                string[] properties = name == "list_wiki_pages"
                    ? ["projectId", "page"]
                    : ["projectId", "pageId", "slug", "view", "heading", "headingIndex", "offset", "limit", "expectedVersion"];
                Assert.Equal(properties, schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
            }

            taiga.PageOverride = new(WikiFixtures.Path, $"[{WikiFixtures.Page()}]", null);
            var list = await client.CallToolAsync("list_wiki_pages",
                new Dictionary<string, object?> { ["projectId"] = 123 }, cancellationToken: token);
            Assert.False(list.IsError == true, GetText(list));
            var item = JsonSerializer.Deserialize<JsonElement>(GetText(list)).GetProperty("items")[0];
            Assert.False(item.TryGetProperty("content", out _));
            var args = new Dictionary<string, object?> { ["projectId"] = 123, ["slug"] = item.GetProperty("slug").GetString() };
            var detail = await client.CallToolAsync("get_wiki_page", args, cancellationToken: token);
            Assert.False(detail.IsError == true, GetText(detail));
            Assert.Equal(WikiFixtures.Markdown, JsonSerializer.Deserialize<JsonElement>(GetText(detail)).GetProperty("content").GetString());
            Assert.Equal("/api/v1/wiki/by_slug?project=123&slug=roadmap", taiga.Requests.Last().PathAndQuery);

            taiga.WikiPageResponse = WikiFixtures.Page("private", project: 99);
            var denied = await client.CallToolAsync("get_wiki_page", args, cancellationToken: token);
            Assert.True(denied.IsError);
            Assert.DoesNotContain("private", GetText(denied));
            var before = taiga.Requests.Count;
            args["pageId"] = 42;
            var invalid = await client.CallToolAsync("get_wiki_page", args, cancellationToken: token);
            Assert.True(invalid.IsError);
            Assert.Contains("exactly one", GetText(invalid));
            Assert.Equal(before, taiga.Requests.Count);
        });
}
