namespace TaigaMCP.Tests;

internal static class UserStoryCreateFixtures
{
    public const string CreatedStory = """
        {
          "id":102,
          "ref":18,
          "project":12,
          "subject":"Allow saved searches",
          "description":"Acceptance: saved searches can be reopened.",
          "status":7,
          "status_extra_info":{"name":"Ready"},
          "assigned_to":42,
          "tags":[["search","#336699"],["saved",null]],
          "milestone":55,
          "points":{"7":23},
          "total_points":5.5,
          "modified_date":"2026-09-28T12:00:00Z",
          "version":4
        }
        """;
}
