using Markdig;
using Markdig.Syntax;
using TaigaMCP.Models;

namespace TaigaMCP.Api;

internal sealed record WikiHeading(int Index, int Level, int? ParentIndex, string Title, int Start)
{
    public WikiHeadingDto Describe()
    {
        const int maxTitle = 512;
        var length = Math.Min(Title.Length, maxTitle);
        if (length > 0 && char.IsHighSurrogate(Title[length - 1])) length--;
        return new WikiHeadingDto
        {
            Index = Index,
            Level = Level,
            ParentIndex = ParentIndex,
            Title = Title[..length],
            TitleTruncated = length < Title.Length
        };
    }
}

internal static class WikiOutline
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation()
        .Build();

    public static List<WikiHeading> Parse(string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MarkdownDocument document;
        try { document = Markdown.Parse(source, Pipeline); }
        catch (ArgumentException)
        {
            throw new TaigaRequestException("Wiki Markdown exceeds parser limits. Use the content view.");
        }
        var headings = new List<WikiHeading>();
        var parents = new Stack<WikiHeading>();

        // Only document headings define sections. Quoted/list examples are not section boundaries.
        foreach (var block in document)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block is not HeadingBlock heading) continue;
            while (parents.Count > 0 && parents.Peek().Level >= heading.Level)
                parents.Pop();

            // The block span starts at the marker/text, after optional Markdown indentation.
            var start = heading.Span.Start;
            while (start > 0 && source[start - 1] is ' ' or '\t') start--;
            var entry = new WikiHeading(headings.Count + 1, heading.Level,
                parents.TryPeek(out var parent) ? parent.Index : null, ReadTitle(source, heading), start);
            headings.Add(entry);
            parents.Push(entry);
        }
        return headings;
    }

    private static string ReadTitle(string source, HeadingBlock heading)
    {
        if (heading.IsSetext)
            return heading.Inline is { } inline ? source.Substring(inline.Span.Start, inline.Span.Length) : string.Empty;

        // A tab after the ATX marker can make Markdig's inline span point into
        // an earlier section. The block span already excludes closing hashes.
        return source.AsSpan(heading.Span.Start + heading.Level, heading.Span.Length - heading.Level)
            .Trim(" \t").ToString();
    }

    public static (WikiHeading Heading, int End) Resolve(
        IReadOnlyList<WikiHeading> headings, int documentLength, string? title, int? index)
    {
        WikiHeading? selected = null;
        if (index.HasValue)
        {
            if (index.Value <= headings.Count)
                selected = headings[index.Value - 1];
        }
        else
        {
            foreach (var candidate in headings)
            {
                if (candidate.Title != title) continue;
                if (selected is not null)
                    throw new ArgumentException("Ambiguous wiki heading. Select a headingIndex from the outline.");
                selected = candidate;
            }
        }

        if (selected is null)
            throw new ArgumentException("Wiki heading not found. Check the current outline.");
        for (var i = selected.Index; i < headings.Count; i++)
        {
            if (headings[i].Level <= selected.Level)
                return (selected, headings[i].Start);
        }
        return (selected, documentLength);
    }
}
