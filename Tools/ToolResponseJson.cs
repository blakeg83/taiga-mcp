using System.Text.Json;
using System.Text.Json.Serialization;
using TaigaMCP.Api;

namespace TaigaMCP.Tools;

internal static class ToolResponseJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions PageOptions = new();

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static string SerializePage<T>(TaigaPage<T> result)
    {
        var envelope = new
        {
            items = JsonSerializer.SerializeToElement(result.Items, Options),
            page = result.Page,
            total = result.Total,
            next_page = result.NextPage,
            has_more = result.HasMore
        };
        return JsonSerializer.Serialize(envelope, PageOptions);
    }
}
