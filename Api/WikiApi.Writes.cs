using System.Net;
using System.Net.Http.Json;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

public sealed partial class WikiApi
{
    public async Task<WikiWriteDto> CreatePageAsync(
        int projectId, string slug, string content, CancellationToken cancellationToken = default)
    {
        WikiPageContract.ValidateSelector(projectId, null, slug);
        WikiPageContract.ValidateText(content, nameof(content));
        await CheckAvailableAsync(projectId, slug, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "wiki")
        {
            Content = JsonContent.Create(new { project = projectId, slug, content })
        };
        return await WritePageAsync(request, projectId, slug, content, null, cancellationToken);
    }

    public async Task<WikiWriteDto> UpdatePageAsync(
        int projectId, int pageId, int version, string expectedContentHash, string oldText, string newText,
        CancellationToken cancellationToken = default)
    {
        WikiPageContract.ValidateSelector(projectId, pageId, null);
        var edit = new WikiEdit(version, expectedContentHash, oldText, newText);
        edit.Validate();
        if (!_editingEnabled)
            throw new TaigaRequestException(
                "Wiki editing is disabled. This installation requires verified concurrent content protection.");

        var original = await ReadDocumentAsync(projectId, pageId, null, cancellationToken);
        var content = edit.Apply(original);
        using var request = new HttpRequestMessage(HttpMethod.Patch, FormattableString.Invariant($"wiki/{pageId}"))
        {
            Content = JsonContent.Create(new { content, version })
        };
        return await WritePageAsync(request, projectId, original.Slug, content, original, cancellationToken);
    }

    private async Task<WikiWriteDto> WritePageAsync(
        HttpRequestMessage request, int projectId, string slug, string content,
        WikiDocument? original, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        WikiDocument written;
        try
        {
            var expectedStatus = original is null ? HttpStatusCode.Created : HttpStatusCode.OK;
            using var result = await transport.ReadWithHeadersAsync(
                request, cancellationToken, WikiPageContract.MaxResponseBytes, expectedStatus,
                versionedWrite: original is not null);
            written = WikiPageContract.ReadDocument(result.Document.RootElement, projectId, original?.Id, slug);
            if (original is not null && written.Version != (long)original.Version + 1)
                throw new TaigaRequestException("Wiki update returned an unexpected version.");
        }
        catch (TaigaRequestException ex) when (original is not null && ex.IsVersionConflict)
        {
            throw new TaigaRequestException(
                $"Wiki conflict for page {original.Id} at requested version {original.Version}. {ex.Message} " +
                "Read the current page and reconsider the original proposal. No retry was sent.", ex.StatusCode);
        }
        catch (TaigaRequestException ex) when (MayHaveApplied(ex))
        {
            throw await ReconcileWriteAsync(projectId, slug, content, original, ex.StatusCode, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw await ReconcileWriteAsync(projectId, slug, content, original, null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw CancelledWrite(cancellationToken);
        }

        return await VerifyWriteAsync(original is null ? "created" : "updated", written, content, cancellationToken);
    }

    private async Task CheckAvailableAsync(int projectId, string slug, CancellationToken cancellationToken)
    {
        try
        {
            await ReadDocumentAsync(projectId, null, slug, cancellationToken);
        }
        catch (TaigaRequestException ex) when (ex.IsMissingResource)
        {
            return;
        }
        catch (TaigaRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new TaigaRequestException(
                "Taiga HTTP 404 did not confirm that the wiki page is absent. Creation stopped.", ex.StatusCode);
        }

        throw new TaigaRequestException("Wiki page already exists at this project and slug. Creation stopped.");
    }

    private static bool MayHaveApplied(TaigaRequestException error)
        => error.StatusCode is null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError
            or (>= HttpStatusCode.OK and < HttpStatusCode.BadRequest);

    private async Task<TaigaRequestException> ReconcileWriteAsync(
        int projectId, string slug, string content, WikiDocument? original, HttpStatusCode? status,
        CancellationToken cancellationToken)
    {
        // A matching page could belong to another writer. Do not infer authorship from content alone.
        var current = await ReadAfterWriteAsync(
            projectId, original?.Id, original is null ? slug : null, cancellationToken);
        var observation = current.Content == content
            ? "matches the requested Markdown"
            : original is not null && current.Version == original.Version && current.Content == original.Content
                ? "still has the original Markdown"
                : "has different Markdown";
        var reason = status.HasValue ? $"Taiga HTTP {(int)status.Value}. " : "";
        return new TaigaRequestException(
            $"{reason}Wiki write may already have applied. Page {current.Id} at version {current.Version} {observation}. " +
            "The write is unverified. Review the page before taking further action.", status);
    }

    private async Task<WikiWriteDto> VerifyWriteAsync(
        string operation, WikiDocument response, string intendedContent, CancellationToken cancellationToken)
    {
        var current = await ReadAfterWriteAsync(response.Project, response.Id, null, cancellationToken);
        if (current.Slug != response.Slug || current.Version != response.Version ||
            current.Content != intendedContent || response.Content != intendedContent)
            throw new TaigaRequestException(
                $"Wiki write may already have applied. Page {response.Id} failed verification at version {current.Version}. " +
                "Check for a concurrent change or Markdown normalization before taking further action.");

        return new WikiWriteDto
        {
            Operation = operation,
            Verified = true,
            Id = current.Id,
            Project = current.Project,
            Slug = current.Slug,
            Version = current.Version,
            ContentHash = current.ContentHash
        };
    }

    private async Task<WikiDocument> ReadAfterWriteAsync(
        int projectId, int? pageId, string? slug, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await ReadDocumentAsync(projectId, pageId, slug, cancellationToken);
        }
        catch (TaigaRequestException ex)
        {
            throw new TaigaRequestException(
                $"Wiki write may already have applied. Verification failed. {ex.Message} Do not retry automatically.",
                ex.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TaigaRequestException("Wiki write may already have applied. Verification timed out. Do not retry automatically.");
        }
        catch (OperationCanceledException)
        {
            throw CancelledWrite(cancellationToken);
        }
    }

    private static OperationCanceledException CancelledWrite(CancellationToken cancellationToken)
        => new("Wiki write may already have applied. Verification was cancelled. Read the page before retrying.",
            cancellationToken);
}
