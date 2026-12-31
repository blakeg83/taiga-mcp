using System.Text.Json;
using System.Text;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

/// <summary>Task operations.</summary>
public sealed class TaskApi
{
    private readonly TaigaTransport _transport;
    private readonly UserStoryApi _userStories;

    public TaskApi(TaigaTransport transport)
        : this(transport, new UserStoryApi(transport))
    {
    }

    public TaskApi(TaigaTransport transport, UserStoryApi userStories)
    {
        _transport = transport;
        _userStories = userStories;
    }

    public async Task<TaskDetailDto> CreateTaskAsync(
        int projectId,
        string subject,
        int? userStoryId = null,
        int? milestoneId = null,
        string? description = null,
        int? status = null,
        int? assigned_to = null,
        string[]? tags = null,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(projectId, nameof(projectId));
        InputValidation.Required(subject, nameof(subject));
        InputValidation.OptionalIds(
            (userStoryId, nameof(userStoryId)),
            (milestoneId, nameof(milestoneId)),
            (status, nameof(status)),
            (assigned_to, nameof(assigned_to)));

        var effectiveMilestoneId = milestoneId;
        if (userStoryId.HasValue)
        {
            var parent = await _userStories.GetUserStoryAsync(userStoryId.Value, cancellationToken);
            if (parent.Project != projectId)
                throw new ArgumentException("userStoryId must belong to projectId.");

            if (milestoneId.HasValue && parent.Milestone != milestoneId)
                throw new ArgumentException("milestoneId must match the parent story milestone.");

            effectiveMilestoneId = null;
        }

        var payload = new TaskCreateDto
        {
            Project = projectId,
            Subject = subject,
            Description = description,
            Status = status,
            AssignedTo = assigned_to,
            Tags = tags,
            UserStory = userStoryId,
            Milestone = effectiveMilestoneId
        };
        var json = JsonSerializer.Serialize(
            payload,
            new JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });

        using var request = new HttpRequestMessage(HttpMethod.Post, "tasks")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        using var document = await _transport.ReadAsync(request, cancellationToken);
        try
        {
            return MapTaskDetail(document.RootElement);
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException(
                "Taiga write may already have applied; response mapping was cancelled. Read the task before retrying.",
                cancellationToken);
        }
        catch (Exception)
        {
            throw new TaigaRequestException(
                "Taiga write may already have applied; response mapping failed. Read the task before retrying.");
        }
    }

    public async Task<TaskDetailDto> GetTaskAsync(
        int taskId,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(taskId, nameof(taskId));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"tasks/{taskId}");
        using var document = await _transport.ReadAsync(request, cancellationToken);
        return MapTaskDetail(document.RootElement);
    }

    public async Task<TaskDetailDto> UpdateTaskAsync(
        int taskId,
        int version,
        string? subject = null,
        string? description = null,
        int? status = null,
        int? assigned_to = null,
        string[]? tags = null,
        bool? isBlocked = null,
        string? blockedNote = null,
        string? comment = null,
        string[]? clearFields = null,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(taskId, nameof(taskId));
        InputValidation.OptionalIds((status, nameof(status)), (assigned_to, nameof(assigned_to)));
        if (version < 0) throw new ArgumentException("version must be nonnegative.");
        if (subject is not null) InputValidation.Required(subject, nameof(subject));

        var clearAssignedTo = ValidateClearFields(clearFields, assigned_to);
        if (subject is null && description is null && status is null && assigned_to is null &&
            tags is null && isBlocked is null && blockedNote is null && !clearAssignedTo &&
            string.IsNullOrWhiteSpace(comment))
            throw new ArgumentException("An update requires a change or a nonblank comment.");

        var payload = new TaskUpdateDto
        {
            Subject = subject,
            Description = description,
            Status = status,
            AssignedTo = assigned_to,
            Tags = tags,
            IsBlocked = isBlocked,
            BlockedNote = blockedNote,
            Comment = comment,
            Version = version
        };
        var json = JsonSerializer.Serialize(payload.ToPatchPayload(clearAssignedTo));

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"tasks/{taskId}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");

        using var document = await _transport.ReadAsync(request, cancellationToken);
        try
        {
            return MapTaskDetail(document.RootElement);
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException(
                "Taiga write may already have applied; response mapping was cancelled. Read the task before retrying.",
                cancellationToken);
        }
        catch (Exception)
        {
            throw new TaigaRequestException(
                "Taiga write may already have applied; response mapping failed. Read the task before retrying.");
        }
    }

    public Task<int> AddCommentAsync(
        int taskId,
        int version,
        string text,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(taskId, nameof(taskId));
        InputValidation.Nonnegative(version, nameof(version));
        InputValidation.Required(text, nameof(text));
        return WorkItemCommentPatch.SendAsync(
            _transport,
            $"tasks/{taskId}",
            "task",
            version,
            text,
            cancellationToken);
    }

    public async Task<IReadOnlyList<TaskDto>> ListTasksAsync(
        int projectId,
        int page = 1,
        CancellationToken cancellationToken = default)
        => (await ListTasksPageAsync(
            projectId,
            new TaskListOptions { Page = page },
            cancellationToken)).Items;

    public async Task<IReadOnlyList<TaskStatusDto>> ListTaskStatusesAsync(
        int projectId,
        int page = 1,
        CancellationToken cancellationToken = default)
        => (await ListTaskStatusesPageAsync(projectId, page, cancellationToken)).Items;

    internal async Task<TaigaPage<TaskStatusDto>> ListTaskStatusesPageAsync(
        int projectId,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(projectId, nameof(projectId));
        InputValidation.Positive(page, nameof(page));

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"task-statuses?project={projectId}&page={page}");
        using var response = await _transport.ReadWithHeadersAsync(request, cancellationToken);
        using var document = response.Document;
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new TaigaRequestException("Taiga returned invalid task status list data.");

        var items = new List<TaskStatusDto>(32);
        foreach (var status in document.RootElement.EnumerateArray())
        {
            var mapped = MapTaskStatus(status);
            if (mapped.Project.HasValue && mapped.Project.Value != projectId)
                throw new TaigaRequestException("Taiga returned task status data for a different project.");

            items.Add(mapped);
        }

        var pageInfo = TaigaPagination.Parse(response.Headers, response.RequestUri);
        return new TaigaPage<TaskStatusDto>(items, page, pageInfo.Total, pageInfo.NextPage, pageInfo.HasMore);
    }

    internal async Task<TaigaPage<TaskDto>> ListTasksPageAsync(
        int projectId,
        TaskListOptions options,
        CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(projectId, nameof(projectId));
        InputValidation.Positive(options.Page, nameof(options.Page));
        ValidateListOptions(options);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            TaskListQueryBuilder.Build(projectId, options));
        using var response = await _transport.ReadWithHeadersAsync(request, cancellationToken);
        using var document = response.Document;
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new TaigaRequestException("Taiga returned invalid task list data.");

        var items = new List<TaskDto>(64);
        foreach (var task in document.RootElement.EnumerateArray())
            items.Add(MapTask(task));

        var pageInfo = TaigaPagination.Parse(response.Headers, response.RequestUri);
        return new TaigaPage<TaskDto>(
            items,
            options.Page,
            pageInfo.Total,
            pageInfo.NextPage,
            pageInfo.HasMore);
    }

    private static void ValidateListOptions(TaskListOptions options)
    {
        if (options.StatusIds is not null)
            foreach (var id in options.StatusIds)
                InputValidation.Positive(id, "statusIds");

        InputValidation.OptionalIds(
            (options.UserStoryId, nameof(options.UserStoryId)),
            (options.MilestoneId, nameof(options.MilestoneId)),
            (options.AssignedTo, nameof(options.AssignedTo)));
    }

    private static bool ValidateClearFields(string[]? clearFields, int? assignedTo)
    {
        if (clearFields is null) return false;

        var clearAssignedTo = false;
        foreach (var field in clearFields)
        {
            if (!string.Equals(field, "assigned_to", StringComparison.Ordinal))
                throw new ArgumentException($"clearFields contains unsupported field '{field}'.");

            clearAssignedTo = true;
        }

        if (clearAssignedTo && assignedTo.HasValue)
            throw new ArgumentException("assigned_to cannot be set and cleared in the same update.");

        return clearAssignedTo;
    }

    private static TaskStatusDto MapTaskStatus(JsonElement status)
    {
        if (status.ValueKind != JsonValueKind.Object)
            throw new TaigaRequestException("Taiga returned invalid task status data.");

        return new TaskStatusDto
        {
            Id = ReadTaskStatusRequiredPositiveInt(status, "id"),
            Project = ReadTaskStatusOptionalPositiveInt(status, "project"),
            Name = ReadTaskStatusOptionalString(status, "name"),
            Slug = ReadTaskStatusOptionalString(status, "slug"),
            Order = ReadTaskStatusOptionalInt(status, "order"),
            Color = ReadTaskStatusOptionalString(status, "color"),
            IsClosed = ReadTaskStatusOptionalBoolean(status, "is_closed")
        };
    }

    private static int ReadTaskStatusRequiredPositiveInt(JsonElement status, string propertyName)
    {
        if (!status.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number <= 0)
            throw new TaigaRequestException($"Taiga returned invalid task status {propertyName} data.");

        return number;
    }

    private static int? ReadTaskStatusOptionalPositiveInt(JsonElement status, string propertyName)
    {
        if (!status.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number <= 0)
            throw new TaigaRequestException($"Taiga returned invalid task status {propertyName} data.");

        return number;
    }

    private static int? ReadTaskStatusOptionalInt(JsonElement status, string propertyName)
    {
        if (!status.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new TaigaRequestException($"Taiga returned invalid task status {propertyName} data.");

        return number;
    }

    private static string? ReadTaskStatusOptionalString(JsonElement status, string propertyName)
    {
        if (!status.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.String)
            throw new TaigaRequestException($"Taiga returned invalid task status {propertyName} data.");

        return value.GetString();
    }

    private static bool? ReadTaskStatusOptionalBoolean(JsonElement status, string propertyName)
    {
        if (!status.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            throw new TaigaRequestException($"Taiga returned invalid task status {propertyName} data.");

        return value.GetBoolean();
    }

    private static TaskDto MapTask(JsonElement task)
    {
        if (task.ValueKind != JsonValueKind.Object)
            throw new TaigaRequestException("Taiga returned invalid task data.");

        return new TaskDto
        {
            Id = ReadRequiredPositiveInt(task, "id"),
            Ref = ReadRequiredPositiveInt(task, "ref"),
            Project = ReadOptionalPositiveInt(task, "project"),
            Subject = ReadOptionalString(task, "subject"),
            StatusId = ReadOptionalPositiveInt(task, "status"),
            Status = ReadStatusName(task),
            AssignedTo = ReadOptionalPositiveInt(task, "assigned_to"),
            UserStory = ReadOptionalPositiveInt(task, "user_story"),
            Milestone = ReadOptionalPositiveInt(task, "milestone"),
            Modified = ReadOptionalString(task, "modified_date"),
            Version = ReadOptionalNonnegativeInt(task, "version")
        };
    }

    private static TaskDetailDto MapTaskDetail(JsonElement task)
    {
        ValidateDetailIdentityAndVersion(task);

        return new TaskDetailDto
        {
            Id = ReadRequiredPositiveInt(task, "id"),
            Ref = ReadRequiredPositiveInt(task, "ref"),
            Project = ReadRequiredPositiveInt(task, "project"),
            Subject = ReadDetailOptionalString(task, "subject"),
            Description = ReadDetailOptionalString(task, "description"),
            StatusId = ReadDetailOptionalPositiveInt(task, "status"),
            Status = ReadStatusName(task),
            AssignedTo = ReadDetailOptionalPositiveInt(task, "assigned_to"),
            UserStory = ReadDetailOptionalPositiveInt(task, "user_story"),
            Milestone = ReadDetailOptionalPositiveInt(task, "milestone"),
            Tags = ReadTags(task),
            Modified = ReadDetailOptionalString(task, "modified_date"),
            DueDate = ReadDetailOptionalString(task, "due_date"),
            DueDateReason = ReadDetailOptionalString(task, "due_date_reason"),
            DueDateStatus = ReadDetailOptionalString(task, "due_date_status"),
            IsBlocked = ReadOptionalBoolean(task, "is_blocked"),
            BlockedNote = ReadDetailOptionalString(task, "blocked_note"),
            IsClosed = ReadOptionalBoolean(task, "is_closed"),
            Version = task.GetProperty("version").GetInt32()
        };
    }

    private static void ValidateDetailIdentityAndVersion(JsonElement task)
    {
        if (task.ValueKind != JsonValueKind.Object)
            throw new TaigaRequestException("Taiga returned invalid task detail data.");

        ReadRequiredPositiveInt(task, "id");
        ReadRequiredPositiveInt(task, "ref");
        ReadRequiredPositiveInt(task, "project");

        if (!task.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) ||
            number < 0)
            throw new TaigaRequestException("Taiga returned invalid task version data.");
    }

    private static int? ReadDetailOptionalPositiveInt(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number <= 0)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return number;
    }

    private static string? ReadDetailOptionalString(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.String)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return value.GetString();
    }

    private static bool? ReadOptionalBoolean(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return value.GetBoolean();
    }

    private static IReadOnlyList<JsonElement>? ReadTags(JsonElement task)
    {
        if (!task.TryGetProperty("tags", out var tags) ||
            tags.ValueKind == JsonValueKind.Null)
            return null;

        if (tags.ValueKind != JsonValueKind.Array)
            throw new TaigaRequestException("Taiga returned invalid task tags data.");

        return tags.EnumerateArray().Select(tag => tag.Clone()).ToArray();
    }

    private static string? ReadStatusName(JsonElement task)
    {
        if (!task.TryGetProperty("status_extra_info", out var extraInfo) ||
            extraInfo.ValueKind != JsonValueKind.Object ||
            !extraInfo.TryGetProperty("name", out var name) ||
            name.ValueKind != JsonValueKind.String)
            return null;

        return name.GetString();
    }

    private static int ReadRequiredPositiveInt(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number <= 0)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return number;
    }

    private static int? ReadOptionalPositiveInt(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number <= 0)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return number;
    }

    private static int? ReadOptionalNonnegativeInt(JsonElement task, string propertyName)
    {
        if (!task.TryGetProperty(propertyName, out var value) ||
            value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) ||
            number < 0)
            throw new TaigaRequestException($"Taiga returned invalid task {propertyName} data.");

        return number;
    }

    private static string? ReadOptionalString(JsonElement task, string propertyName)
        => task.TryGetProperty(propertyName, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
