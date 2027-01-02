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
        cancellationToken.ThrowIfCancellationRequested();

        WikiDocument created;
        try
        {
            created = await PostPageAsync(projectId, slug, content, cancellationToken);
        }
        catch (TaigaRequestException ex) when (MayHaveApplied(ex))
        {
            throw await ReconcileCreationAsync(projectId, slug, content, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw await ReconcileCreationAsync(projectId, slug, content, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw CancelledWrite(cancellationToken);
        }

        return await VerifyWriteAsync("created", created, content, cancellationToken);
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

    private async Task<WikiDocument> PostPageAsync(
        int projectId, string slug, string content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "wiki")
        {
            Content = JsonContent.Create(new { project = projectId, slug, content })
        };
        using var response = await transport.ReadWithHeadersAsync(
            request, cancellationToken, WikiPageContract.MaxResponseBytes, HttpStatusCode.Created);
        return WikiPageContract.ReadDocument(response.Document.RootElement, projectId, null, slug);
    }

    private static bool MayHaveApplied(TaigaRequestException error)
        => error.StatusCode is null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError
            or (>= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices);

    private async Task<TaigaRequestException> ReconcileCreationAsync(
        int projectId, string slug, string content, CancellationToken cancellationToken)
    {
        // A matching page could belong to a racing creator. Never claim credit for an uncertain POST.
        var current = await ReadAfterWriteAsync(projectId, null, slug, cancellationToken);
        var observation = current.Content == content ? "matches the requested Markdown" : "has different Markdown";
        return new TaigaRequestException(
            $"Wiki creation may already have applied. Page {current.Id} at version {current.Version} {observation}. " +
            "Creation is unverified. Review the page before taking further action.");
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
