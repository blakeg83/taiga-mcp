using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace TaigaMCP.Tests;

public sealed partial class McpIntegrationTests
{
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
                    : ["projectId", "pageId", "slug", "view"];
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
