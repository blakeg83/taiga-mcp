using System.Text.Json;
using ModelContextProtocol;
using TaigaMCP.Api;
using TaigaMCP.Tools;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class StatusFieldTests
{
    [Theory]
    [InlineData("task")]
    [InlineData("epic")]
    [InlineData("user story")]
    public async Task OptionalFieldsPreserveZeroAndFalse(string resource)
    {
        var page = await ReadAsync(resource, """
            [
              {"id":1},
              {"id":2,"project":null,"order":null,"is_closed":null,"name":null},
              {"id":3,"project":123,"order":0,"is_closed":false,"is_archived":false,"wip_limit":0}
            ]
            """);
        var items = page.GetProperty("items");
        Assert.Single(items[0].EnumerateObject());
        Assert.Single(items[1].EnumerateObject());
        Assert.Equal(0, items[2].GetProperty("order").GetInt32());
        Assert.False(items[2].GetProperty("is_closed").GetBoolean());
        Assert.Equal(resource == "user story", items[2].TryGetProperty("is_archived", out var archived));
        Assert.Equal(resource == "user story", items[2].TryGetProperty("wip_limit", out var limit));
        if (resource == "user story")
        {
            Assert.False(archived.GetBoolean());
            Assert.Equal(0, limit.GetInt32());
        }
    }

    public static IEnumerable<object[]> InvalidFields()
    {
        foreach (var resource in new[] { "task", "epic", "user story" })
        {
            yield return [resource, "id", "[{}]"];
            yield return [resource, "id", """[{"id":null}]"""];
            yield return [resource, "id", """[{"id":0}]"""];
            yield return [resource, "project", """[{"id":1,"project":0}]"""];
            yield return [resource, "name", """[{"id":1,"name":false}]"""];
            yield return [resource, "order", """[{"id":1,"order":"secret"}]"""];
            yield return [resource, "is_closed", """[{"id":1,"is_closed":0}]"""];
        }
        yield return ["user story", "is_archived", """[{"id":1,"is_archived":1}]"""];
        yield return ["user story", "wip_limit", """[{"id":1,"wip_limit":"secret"}]"""];
    }

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task InvalidFieldsKeepResourceAndFieldContext(string resource, string field, string body)
    {
        var error = await Assert.ThrowsAsync<McpException>(() => ReadAsync(resource, body));
        Assert.Equal($"Taiga returned invalid {resource} status {field} data.", error.Message);
    }

    private static async Task<JsonElement> ReadAsync(string resource, string body)
    {
        var route = resource.Replace(" ", "");
        var handler = new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, $"/api/v1/{route}-statuses", body);
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var json = resource switch
            {
                "task" => await new TaskTools(new TaskApi(transport)).ListTaskStatuses(123),
                "epic" => await new EpicTools(new EpicApi(transport)).ListEpicStatuses(123),
                "user story" => await new UserStoryTools(new UserStoryApi(transport)).ListUserStoryStatuses(123),
                _ => throw new ArgumentOutOfRangeException(nameof(resource))
            };
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
    }
}
