using System.Text.Json.Serialization;

namespace TaigaMCP.Models;

public sealed record WikiPageSummaryDto
{
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    [JsonPropertyName("project")]
    public required int Project { get; init; }

    [JsonPropertyName("slug")]
    public required string Slug { get; init; }

    [JsonPropertyName("version")]
    public int? Version { get; init; }

    [JsonPropertyName("modified_date")]
    public string? ModifiedDate { get; init; }
}

public record WikiPageDto
{
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    [JsonPropertyName("project")]
    public required int Project { get; init; }

    [JsonPropertyName("slug")]
    public required string Slug { get; init; }

    [JsonPropertyName("version")]
    public required int Version { get; init; }

    [JsonPropertyName("content_hash")]
    public required string ContentHash { get; init; }
}

public sealed record WikiReadDto : WikiPageDto
{
    [JsonPropertyName("view")]
    public string View { get; init; } = "content";

    [JsonPropertyName("content")]
    public required string Content { get; init; }
}
