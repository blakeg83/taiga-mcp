using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TaigaMCP.Config;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

public sealed partial class WikiApi(TaigaTransport transport, IOptions<TaigaOptions>? options = null)
{
    private readonly bool _editingEnabled = options?.Value.WikiEditingEnabled == true;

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
        string? heading = null, int? headingIndex = null, int offset = 0, int? limit = null, int? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        WikiPageContract.ValidateSelector(projectId, pageId, slug);
        var selection = new WikiView(view, heading, headingIndex, offset, limit, expectedVersion);
        selection.Validate(pageId);
        var page = await ReadDocumentAsync(projectId, pageId, slug, cancellationToken);
        return selection.Read(page, cancellationToken);
    }

    private async Task<WikiDocument> ReadDocumentAsync(
        int projectId, int? pageId, string? slug, CancellationToken cancellationToken)
    {
        var route = pageId.HasValue
            ? FormattableString.Invariant($"wiki/{pageId.Value}")
            : FormattableString.Invariant($"wiki/by_slug?project={projectId}&slug={Uri.EscapeDataString(slug!)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        using var result = await transport.ReadWithHeadersAsync(
            request, cancellationToken, WikiPageContract.MaxResponseBytes, HttpStatusCode.OK,
            confirmsAbsence: slug is null ? null : WikiPageContract.IsMissingPage);
        return WikiPageContract.ReadDocument(result.Document.RootElement, projectId, pageId, slug);
    }
}
