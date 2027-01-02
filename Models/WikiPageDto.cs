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

public sealed record WikiWriteDto : WikiPageDto
{
    [JsonPropertyName("operation")]
    public required string Operation { get; init; }

    [JsonPropertyName("verified")]
    public required bool Verified { get; init; }
}

public sealed record WikiReadDto : WikiPageDto
{
    [JsonPropertyName("view")]
    public required string View { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("headings")]
    public IReadOnlyList<WikiHeadingDto>? Headings { get; init; }

    [JsonPropertyName("section")]
    public WikiHeadingDto? Section { get; init; }

    [JsonPropertyName("offset")]
    public int Offset { get; init; }

    [JsonPropertyName("next_offset")]
    public int? NextOffset { get; init; }

    [JsonPropertyName("total_length")]
    public required int TotalLength { get; init; }

    [JsonPropertyName("partial")]
    public bool Partial => Offset != 0 || NextOffset.HasValue;

    [JsonPropertyName("is_complete_page")]
    public bool IsCompletePage => View == "content" && !Partial;
}

public sealed record WikiHeadingDto
{
    [JsonPropertyName("index")]
    public required int Index { get; init; }

    [JsonPropertyName("level")]
    public required int Level { get; init; }

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("title_truncated")]
    public bool TitleTruncated { get; init; }

    [JsonPropertyName("parent_index")]
    public int? ParentIndex { get; init; }
}
