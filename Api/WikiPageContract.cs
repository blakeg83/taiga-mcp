using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

// Only a complete, validated page can supply a fingerprint or serve as the source for a view.
internal sealed record WikiDocument(int Id, int Project, string Slug, int Version, string Content)
{
    public string ContentHash { get; } =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content))).ToLowerInvariant();
}

internal static class WikiPageContract
{
    public const int MaxResponseBytes = 16 * 1024 * 1024;
    public const int MaxDocumentLength = 1_048_576;
    public const int DefaultLimit = 16_384;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static void ValidateText(string text, string name)
    {
        InputValidation.Required(text, name);
        if (text.Length > MaxDocumentLength)
            throw new ArgumentException($"{name} exceeds the supported document size.");
        try { StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { throw new ArgumentException($"{name} must contain valid Unicode."); }
    }

    public static void ValidateSelector(int projectId, int? pageId, string? slug)
    {
        InputValidation.Positive(projectId, nameof(projectId));
        if (pageId.HasValue == (slug is not null))
            throw new ArgumentException("Supply exactly one of pageId or slug.");
        if (pageId.HasValue)
            InputValidation.Positive(pageId.Value, nameof(pageId));
        else
        {
            ValidateText(slug!, nameof(slug));
            if (slug!.EnumerateRunes().Count() > 500)
                throw new ArgumentException("slug must be at most 500 characters.");
        }
    }

    public static bool IsMissingPage(JsonElement error)
    {
        // A proxy's generic 404 or a missing project cannot justify creating a page.
        var typed = error.TryGetProperty("_error_type", out var type);
        if (typed && (type.ValueKind != JsonValueKind.String || !type.ValueEquals("taiga.base.exceptions.NotFound")))
            return false;
        if (!error.TryGetProperty("_error_message", out var message))
            return typed && error.GetPropertyCount() == 1;
        if (error.GetPropertyCount() != (typed ? 2 : 1) || message.ValueKind != JsonValueKind.String)
            return false;

        return message.ValueEquals("No WikiPage matches the given query.") ||
            (typed && message.GetString() is "Not found." or "Not found");
    }

    public static WikiPageSummaryDto ReadSummary(JsonElement item, int projectId)
    {
        try { return ParseSummary(item, projectId); }
        catch (InvalidOperationException) { throw InvalidPage(); } // Invalid UTF-8 or escaped surrogate.
    }

    private static WikiPageSummaryDto ParseSummary(JsonElement item, int projectId)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw InvalidPage();

        // Reject ambiguous identity/content instead of trusting the last duplicate key.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in item.EnumerateObject())
        {
            if (field.Name is "id" or "project" or "slug" or "version" or "content" && !seen.Add(field.Name))
                throw InvalidPage();
        }

        if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt32(out var pageId) || pageId <= 0 ||
            !item.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.Number ||
            !project.TryGetInt32(out var actualProject) || actualProject <= 0 ||
            !item.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(slug.GetString()))
            throw InvalidPage();
        if (actualProject != projectId)
            throw IdentityConflict();

        int? version = null;
        if (item.TryGetProperty("version", out var value) && value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < 0)
                throw InvalidPage();
            version = number;
        }

        return new WikiPageSummaryDto
        {
            Id = pageId,
            Project = actualProject,
            Slug = slug.GetString()!,
            Version = version,
            ModifiedDate = item.TryGetProperty("modified_date", out var date) && date.ValueKind == JsonValueKind.String
                ? date.GetString() : null
        };
    }

    public static WikiDocument ReadDocument(JsonElement item, int projectId, int? pageId, string? slug)
    {
        var page = ReadSummary(item, projectId);
        if ((pageId.HasValue && page.Id != pageId) || (slug is not null && page.Slug != slug))
            throw IdentityConflict();
        if (page.Version is null || !item.TryGetProperty("content", out var value) ||
            value.ValueKind != JsonValueKind.String)
            throw InvalidPage();

        string content;
        try { content = value.GetString()!; }
        catch (InvalidOperationException) { throw InvalidPage(); }
        if (content.Length > MaxDocumentLength)
            throw new TaigaRequestException("Wiki page exceeds the supported document size.");
        return new WikiDocument(page.Id, page.Project, page.Slug, page.Version.Value, content);
    }

    private static TaigaRequestException InvalidPage()
        => new("Taiga returned invalid or mismatched wiki page data.");

    private static TaigaRequestException IdentityConflict()
        => new("Wiki identity conflict. Check the selected project and page before proceeding.");
}
