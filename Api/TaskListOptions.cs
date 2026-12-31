namespace TaigaMCP.Api;

internal sealed record TaskListOptions
{
    public int Page { get; init; } = 1;
    public IReadOnlyList<int>? StatusIds { get; init; }
    public int? UserStoryId { get; init; }
    public int? MilestoneId { get; init; }
    public int? AssignedTo { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string? Query { get; init; }
    public bool IncludeClosed { get; init; }
}
