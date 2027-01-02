using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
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
