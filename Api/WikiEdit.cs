namespace TaigaMCP.Api;

internal sealed class WikiEdit(int version, string expectedContentHash, string oldText, string newText)
{
    public void Validate()
    {
        InputValidation.Nonnegative(version, nameof(version));
        if (expectedContentHash is not { Length: 64 } || !expectedContentHash.All(char.IsAsciiHexDigit))
            throw new ArgumentException("expectedContentHash must be a complete SHA-256 hexadecimal fingerprint.");
        WikiPageContract.ValidateText(oldText, nameof(oldText));
        WikiPageContract.ValidateText(newText, nameof(newText));
        if (oldText == newText)
            throw new ArgumentException("newText must differ from oldText.");
    }

    public string Apply(WikiDocument current)
    {
        if (version != current.Version || !current.ContentHash.Equals(expectedContentHash, StringComparison.OrdinalIgnoreCase))
            throw new TaigaRequestException(
                $"Wiki version or content conflict for page {current.Id}. Current version is {current.Version}. " +
                "Read the current page and reconsider the original proposal.");

        var source = current.Content;
        var start = source.IndexOf(oldText, StringComparison.Ordinal);
        if (start < 0)
            throw new ArgumentException("oldText was not found in the current wiki page.");
        // Advance by one to detect even overlapping occurrences.
        if (source.IndexOf(oldText, start + 1, StringComparison.Ordinal) >= 0)
            throw new ArgumentException("oldText is ambiguous. Include enough source to match exactly once.");

        var before = source.AsSpan(0, start);
        var after = source.AsSpan(start + oldText.Length);
        // A leading byte order mark is not independent page content.
        if (before.TrimStart('\uFEFF').IsWhiteSpace() && after.IsWhiteSpace())
            throw new ArgumentException("A targeted wiki edit cannot replace the entire page.");
        if (before.Length + newText.Length + after.Length > WikiPageContract.MaxDocumentLength)
            throw new ArgumentException("The edited wiki page exceeds the supported document size.");

        return string.Concat(before, newText, after);
    }
}
