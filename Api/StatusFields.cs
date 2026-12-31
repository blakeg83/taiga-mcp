using System.Text.Json;

namespace TaigaMCP.Api;

internal readonly struct StatusFields(JsonElement status, string resource)
{
    public int Id => OptionalPositiveInt("id") ?? throw Invalid("id");
    public int? Project => OptionalPositiveInt("project");
    public string? Name => OptionalString("name");
    public string? Slug => OptionalString("slug");
    public int? Order => OptionalInt("order");
    public string? Color => OptionalString("color");
    public bool? IsClosed => OptionalBoolean("is_closed");

    public int? OptionalInt(string field)
    {
        if (!status.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw Invalid(field);

        return number;
    }

    public bool? OptionalBoolean(string field)
    {
        if (!status.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Invalid(field);

        return value.GetBoolean();
    }

    private int? OptionalPositiveInt(string field)
    {
        var number = OptionalInt(field);
        return number is <= 0 ? throw Invalid(field) : number;
    }

    private string? OptionalString(string field)
    {
        if (!status.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw Invalid(field);

        return value.GetString();
    }

    private TaigaRequestException Invalid(string field)
        => new($"Taiga returned invalid {resource} status {field} data.");
}
