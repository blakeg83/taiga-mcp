using System.Diagnostics;

namespace TaigaMCP.Tests;

internal static class McpTestEnvironment
{
    public static Dictionary<string, string> Create(FakeTaigaHttpServer taiga, string? transport = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["TAIGA__BASEURL"] = taiga.BaseUrl,
            ["TAIGA__USERNAME"] = "integration-user",
            ["TAIGA__PASSWORD"] = "integration-password",
            ["DOTNET_NOLOGO"] = "1"
        };
        if (transport is not null)
            settings["MCP__TRANSPORT"] = transport;
        return settings;
    }

    public static void Apply(ProcessStartInfo child, IReadOnlyDictionary<string, string> settings)
    {
        foreach (var key in child.Environment.Keys.ToArray())
        {
            if (key.StartsWith("TAIGA__", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("MCP__", StringComparison.OrdinalIgnoreCase))
                child.Environment.Remove(key);
        }

        foreach (var (key, value) in settings)
            child.Environment[key] = value;
    }
}
