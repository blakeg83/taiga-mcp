using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TaigaMCP.Api;
using TaigaMCP.Config;

namespace TaigaMCP.Tests;

internal static class WikiFixtures
{
    public static WikiApi Editable(TaigaTransport transport)
        => new(transport, Options.Create(new TaigaOptions
        {
            BaseUrl = TaigaTestClient.BaseUrl,
            WikiEditVerifiedBaseUrl = TaigaTestClient.BaseUrl
        }));

    public const string Path = "/api/v1/wiki";
    public const string BySlug = Path + "/by_slug";
    public const string Missing = """{"_error_message":"No WikiPage matches the given query."}""";

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = AuthenticationTests.Json(body);
        response.StatusCode = status;
        return response;
    }
    public const string Fuel = "## D66 — Intervention\r\nReduce stored fuel only in a new branch.\r\n\r\n";
    public const string Observation = "## D67 — Observation\r\nObservation cannot alter simulation state.  \r\n" +
        "### Checks\n- [Read state](#state)\r\n\r\n| Before | After |\n| --- | --- |\n| ① | ① |\n\n" +
        "```md\r\n## Example only\r\n```\r\n\r\n";
    public static string Laboratory => "# Simulation Laboratory\n" + Fuel + Observation +
        "# World Forge\nUnrelated material\n" + new string('x', 40_000);
    public const string Markdown = "# Roadmap 🚀\r\n\r\n- plan **cafe\u0301**  \n\tend\n";

    public static string Page(
        string content = Markdown, int version = 12, int id = 42, string slug = "roadmap", int project = 123)
        => JsonSerializer.Serialize(new { id, project, slug, content, version, html = "private-rendered-sentinel" });

    public static FakeHttpMessageHandler Get(string json, string suffix = "/42")
        => new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, Path + suffix, json);
}
