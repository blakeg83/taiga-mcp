using System.Text.Json;

namespace TaigaMCP.Tests;

internal static class WikiFixtures
{
    public const string Path = "/api/v1/wiki";
    public const string Markdown = "# Roadmap 🚀\r\n\r\n- plan **cafe\u0301**  \n\tend\n";

    public static string Page(
        string content = Markdown, int version = 12, int id = 42, string slug = "roadmap", int project = 123)
        => JsonSerializer.Serialize(new { id, project, slug, content, version, html = "private-rendered-sentinel" });

    public static FakeHttpMessageHandler Get(string json, string suffix = "/42")
        => new FakeHttpMessageHandler().AddJsonRoute(HttpMethod.Get, Path + suffix, json);
}
