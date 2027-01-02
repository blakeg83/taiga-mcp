using System.Net;
using System.Text.Json;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

public sealed class WikiApi(TaigaTransport transport)
{
    internal async Task<TaigaPage<WikiPageSummaryDto>> ListPagesAsync(
        int projectId, int page = 1, CancellationToken cancellationToken = default)
    {
        InputValidation.Positive(projectId, nameof(projectId));
        InputValidation.Positive(page, nameof(page));
        var route = FormattableString.Invariant($"wiki?project={projectId}&page={page}");
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        using var result = await transport.ReadWithHeadersAsync(
            request, cancellationToken, WikiPageContract.MaxResponseBytes, HttpStatusCode.OK);
        var root = result.Document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
            throw new TaigaRequestException("Taiga returned an invalid wiki page list.");

        var items = new List<WikiPageSummaryDto>();
        foreach (var item in root.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(WikiPageContract.ReadSummary(item, projectId));
        }

        var info = TaigaPagination.Parse(result.Headers, result.RequestUri);
        return new TaigaPage<WikiPageSummaryDto>(items, page, info.Total, info.NextPage, info.HasMore);
    }

    public async Task<WikiReadDto> GetPageAsync(
        int projectId, int? pageId = null, string? slug = null, string view = "content",
        CancellationToken cancellationToken = default)
    {
        WikiPageContract.ValidateSelector(projectId, pageId, slug);
        if (view != "content")
            throw new ArgumentException("view must be content.");

        var page = await ReadDocumentAsync(projectId, pageId, slug, cancellationToken);
        if (page.Content.Length > WikiPageContract.DefaultLimit)
            throw new TaigaRequestException("Wiki content exceeds the supported view size.");
        return new WikiReadDto
        {
            Id = page.Id,
            Project = page.Project,
            Slug = page.Slug,
            Version = page.Version,
            ContentHash = page.ContentHash,
            Content = page.Content
        };
    }

    private async Task<WikiDocument> ReadDocumentAsync(
        int projectId, int? pageId, string? slug, CancellationToken cancellationToken)
    {
        var route = pageId.HasValue
            ? FormattableString.Invariant($"wiki/{pageId.Value}")
            : FormattableString.Invariant($"wiki/by_slug?project={projectId}&slug={Uri.EscapeDataString(slug!)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        using var result = await transport.ReadWithHeadersAsync(
            request, cancellationToken, WikiPageContract.MaxResponseBytes, HttpStatusCode.OK);
        return WikiPageContract.ReadDocument(result.Document.RootElement, projectId, pageId, slug);
    }
}
