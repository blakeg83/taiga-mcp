using TaigaMCP.Models;

namespace TaigaMCP.Api;

internal sealed record WikiView(
    string View, string? Heading, int? HeadingIndex, int Offset, int? Limit, int? ExpectedVersion)
{
    public int PageSize => Limit ?? (View == "outline" ? 64 : WikiPageContract.DefaultLimit);

    public void Validate(int? pageId)
    {
        if (View is not ("content" or "outline" or "section"))
            throw new ArgumentException("view must be content, outline or section.");
        if (View == "section")
        {
            if ((Heading is null) == (HeadingIndex is null))
                throw new ArgumentException("A section requires exactly one of heading or headingIndex.");
            if (Heading is not null) InputValidation.Required(Heading, "heading");
            if (HeadingIndex.HasValue) InputValidation.Positive(HeadingIndex.Value, "headingIndex");
        }
        else if (Heading is not null || HeadingIndex.HasValue)
            throw new ArgumentException("Only section accepts heading or headingIndex.");

        InputValidation.Nonnegative(Offset, "offset");
        if (ExpectedVersion.HasValue) InputValidation.Nonnegative(ExpectedVersion.Value, "expectedVersion");
        if (Offset > 0 && (!ExpectedVersion.HasValue || !pageId.HasValue))
            throw new ArgumentException("Continuation requires the original pageId and expectedVersion.");
        if (View == "outline" ? PageSize is < 1 or > 128 : PageSize is < 2 or > 32_768)
            throw new ArgumentException("limit must be 1–128 headings or 2–32768 UTF-16 code units.");
    }

    public WikiReadDto Read(WikiDocument page, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ExpectedVersion.HasValue && page.Version != ExpectedVersion)
            throw new TaigaRequestException(
                $"Wiki version conflict. Current version is {page.Version}. Restart the read.");

        var headings = View == "content" ? null : WikiOutline.Parse(page.Content, cancellationToken);
        WikiHeading? section = null;
        var end = page.Content.Length;
        if (View == "section")
            (section, end) = WikiOutline.Resolve(headings!, end, Heading, HeadingIndex);

        var start = section?.Start ?? 0;
        var length = View == "outline" ? headings!.Count : end - start;
        if (Offset > 0 && Offset >= length)
            throw new ArgumentException("offset is outside this wiki view.");

        var next = Math.Min(Offset + PageSize, length);
        string? content = null;
        IReadOnlyList<WikiHeadingDto>? outline = null;
        if (View == "outline")
        {
            outline = headings!.Skip(Offset).Take(PageSize).Select(h => h.Describe()).ToArray();
        }
        else
        {
            if (SplitsPair(page.Content, start + Offset))
                throw new ArgumentException("offset splits a Unicode character or CRLF pair.");
            if (SplitsPair(page.Content, start + next)) next--;
            content = page.Content[(start + Offset)..(start + next)];
        }

        return new WikiReadDto
        {
            Id = page.Id,
            Project = page.Project,
            Slug = page.Slug,
            Version = page.Version,
            ContentHash = page.ContentHash,
            View = View,
            Content = content,
            Section = section?.Describe(),
            Headings = outline,
            Offset = Offset,
            TotalLength = length,
            NextOffset = next < length ? next : null
        };
    }

    private static bool SplitsPair(string source, int position)
        => position > 0 && position < source.Length &&
            (char.IsLowSurrogate(source[position]) ||
             (source[position - 1] == '\r' && source[position] == '\n'));
}
