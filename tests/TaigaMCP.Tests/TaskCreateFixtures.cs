namespace TaigaMCP.Tests;

internal static class TaskCreateFixtures
{
    public const string ParentStoryWithSprint = """
        {
          "id":102,
          "ref":18,
          "project":12,
          "subject":"Allow saved searches",
          "status":7,
          "status_extra_info":{"name":"Ready"},
          "milestone":55,
          "version":4
        }
        """;

    public const string ParentStoryWithoutSprint = """
        {
          "id":103,
          "ref":19,
          "project":12,
          "subject":"Capture saved-search requirements",
          "status":7,
          "status_extra_info":{"name":"Ready"},
          "milestone":null,
          "version":2
        }
        """;

    public const string CreatedTask = """
        {
          "id":203,
          "ref":17,
          "project":12,
          "subject":"Implement saved-search endpoint",
          "description":"**Acceptance:** preserve Markdown and Unicode — ✓",
          "status":11,
          "status_extra_info":{"name":"Ready"},
          "assigned_to":42,
          "user_story":102,
          "milestone":55,
          "tags":[["search","#336699"]],
          "modified_date":"2026-09-28T12:00:00Z",
          "version":2
        }
        """;
}
