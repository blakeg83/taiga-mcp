namespace TaigaMCP.Api;

internal static class InputValidation
{
    public static void Positive(int value, string name)
    {
        if (value <= 0) throw new ArgumentException($"{name} must be positive.");
    }

    public static void Positive(long value, string name)
    {
        if (value <= 0) throw new ArgumentException($"{name} must be positive.");
    }

    public static void Nonnegative(int value, string name)
    {
        if (value < 0) throw new ArgumentException($"{name} must be nonnegative.");
    }

    public static void Required(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"{name} must not be blank.");
    }

    public static (bool ClearAssignedTo, bool ClearMilestone) ClearFields(
        string[]? clearFields,
        int? assignedTo,
        bool allowMilestone = false)
    {
        var clearAssignedTo = false;
        var clearMilestone = false;
        foreach (var field in clearFields ?? [])
        {
            if (field == "assigned_to")
                clearAssignedTo = true;
            else if (allowMilestone && field == "milestone")
                clearMilestone = true;
            else
                throw new ArgumentException($"clearFields contains unsupported field '{field}'.");
        }

        if (clearAssignedTo && assignedTo.HasValue)
            throw new ArgumentException("assigned_to cannot be set and cleared in the same update.");

        return (clearAssignedTo, clearMilestone);
    }

    public static void OptionalIds(params (int? Value, string Name)[] fields)
    {
        foreach (var (value, name) in fields)
            if (value.HasValue) Positive(value.Value, name);
    }
}
