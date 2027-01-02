using System.Net;
using System.Security;
using System.Text.Json;

namespace TaigaMCP.Api;

public sealed class TaigaRequestException : HttpRequestException
{
    public TaigaRequestException(
        string message,
        HttpStatusCode? status = null,
        bool isDuplicateRelationship = false)
        : base(message, null, status)
    {
        IsDuplicateRelationship = isDuplicateRelationship;
    }

    internal bool IsDuplicateRelationship { get; }
    internal bool IsMissingResource { get; init; }
    internal bool IsVersionConflict { get; init; }
}

internal sealed class TaigaReadResult : IDisposable
{
    public TaigaReadResult(
        JsonDocument document,
        IReadOnlyDictionary<string, string[]> headers,
        Uri requestUri)
    {
        Document = document;
        Headers = headers;
        RequestUri = requestUri;
    }

    public JsonDocument Document { get; }
    public IReadOnlyDictionary<string, string[]> Headers { get; }
    public Uri RequestUri { get; }

    public void Dispose() => Document.Dispose();
}

public sealed class TaigaTransport(IHttpClientFactory clients, AuthClient auth)
{
    // Caller owns the request and returned document; transport owns every response.
    public async Task<JsonDocument> ReadAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        var result = await ReadWithHeadersAsync(request, cancellationToken);
        return result.Document;
    }

    public async Task SendNoContentAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken = default,
        string writeTarget = "relationship")
    {
        var applied = false;
        try
        {
            using var http = clients.CreateClient("taiga");
            using var response = await auth.SendAsync(http, request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            applied = true;
            if (response.StatusCode != HttpStatusCode.NoContent)
                throw new TaigaRequestException(
                    $"Taiga returned unexpected HTTP {(int)response.StatusCode} for a no-content {writeTarget} write; the write may already have applied. Read the {writeTarget} before retrying.",
                    response.StatusCode);
        }
        catch (OperationCanceledException exception) when (IsHttpTimeout(exception, cancellationToken))
        {
            throw new TaigaRequestException(
                $"Taiga request timed out; the {writeTarget} write may already have applied. Read the {writeTarget} before retrying.");
        }
        catch (OperationCanceledException) when (applied)
        {
            throw new OperationCanceledException(
                $"Taiga {writeTarget} write may already have applied; response handling was cancelled. Read the {writeTarget} before retrying.",
                cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (TaigaRequestException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new TaigaRequestException(
                $"Taiga transport failure; the {writeTarget} write may already have applied. Read the {writeTarget} before retrying.");
        }
    }

    internal async Task<TaigaDownloadResult> DownloadAsync(
        AttachmentDownloadPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        InputValidation.Positive(plan.MaximumBytes, nameof(plan.MaximumBytes));

        var temporaryPath = CreateTemporaryPath(plan.DestinationPath);
        var completed = false;
        try
        {
            var currentUri = plan.SourceUri;
            var authenticationOrigin = plan.AuthenticationOrigin;
            for (var redirect = 0; ; redirect++)
            {
                using var http = clients.CreateClient("taiga");
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                using var response = await SendDownloadRequestAsync(
                    http,
                    request,
                    authenticationOrigin is not null && AttachmentDownloadContract.IsSameOrigin(currentUri, authenticationOrigin),
                    cancellationToken);

                if (IsRedirect(response.StatusCode))
                {
                    if (redirect >= 5 || response.Headers.Location is null)
                        throw new TaigaRequestException("Taiga attachment returned too many or invalid redirects.");

                    currentUri = ResolveRedirect(currentUri, response.Headers.Location);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.Forbidden)
                    throw new TaigaRequestException(
                        "Taiga attachment download HTTP 403: media access denied. The media URL may be missing a valid signed token or media permissions may deny access.",
                        response.StatusCode);
                await EnsureSuccessAsync(response, cancellationToken);
                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > plan.MaximumBytes)
                    throw new TaigaRequestException($"attachment exceeds the configured maximum size of {plan.MaximumBytes} bytes.");
                if (!plan.ExpectedBytes.HasValue)
                    throw new TaigaRequestException("Taiga attachment metadata did not provide a declared size.");

                var bytesWritten = await WriteDownloadAsync(response, temporaryPath, plan.MaximumBytes, cancellationToken);
                if (plan.ExpectedBytes.HasValue && bytesWritten != plan.ExpectedBytes.Value)
                    throw new TaigaRequestException("Taiga attachment response did not match its declared attachment size.");

                if (contentLength.HasValue && bytesWritten != contentLength.Value)
                    throw new TaigaRequestException("Taiga attachment response ended before its declared content length.");

                try
                {
                    File.Move(temporaryPath, plan.DestinationPath);
                    completed = true;
                    return new TaigaDownloadResult(plan.DestinationPath, bytesWritten);
                }
                catch (IOException)
                {
                    throw new TaigaRequestException("attachment download could not be placed at the requested destination; an existing file was not overwritten.");
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (TaigaRequestException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new TaigaRequestException("Taiga attachment download failed while accessing the network or local destination.");
        }
        finally
        {
            if (!completed)
                TryDelete(temporaryPath);
        }
    }

    internal async Task<TaigaReadResult> ReadWithHeadersAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken = default,
        int? maxResponseBytes = null,
        HttpStatusCode? expectedStatus = null,
        Func<JsonElement, bool>? confirmsAbsence = null,
        bool versionedWrite = false)
    {
        var write = request.Method != HttpMethod.Get;
        var applied = false;
        try
        {
            using var http = clients.CreateClient("taiga");
            var requestUri = request.RequestUri is { IsAbsoluteUri: true } absolute
                ? absolute
                : new Uri(http.BaseAddress ?? new Uri("http://localhost/"), request.RequestUri ?? new Uri("", UriKind.Relative));
            using var response = await auth.SendAsync(http, request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken, write ? null : confirmsAbsence, versionedWrite);
            applied = write;
            if (expectedStatus.HasValue && response.StatusCode != expectedStatus)
                throw new TaigaRequestException($"Taiga returned unexpected HTTP {(int)response.StatusCode}.", response.StatusCode);
            var headers = response.Headers
                .Concat(response.Content.Headers)
                .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.SelectMany(pair => pair.Value).ToArray(),
                    StringComparer.OrdinalIgnoreCase);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var document = maxResponseBytes.HasValue
                ? await ReadBoundedJsonAsync(stream, response.Content.Headers.ContentLength, maxResponseBytes.Value, cancellationToken)
                : await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return new TaigaReadResult(document, headers, requestUri);
        }
        catch (OperationCanceledException exception) when (IsHttpTimeout(exception, cancellationToken))
        {
            throw new TaigaRequestException(write
                ? "Taiga request timed out; the write may already have applied. Read the entity before retrying."
                : "Taiga request timed out.");
        }
        catch (OperationCanceledException) when (write && applied)
        {
            throw new OperationCanceledException("Taiga write may already have applied; response reading was cancelled. Read the entity before retrying.", cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (TaigaRequestException) { throw; }
        catch (JsonException)
        {
            throw new TaigaRequestException(applied
                ? "Taiga write may already have applied; its response was invalid. Read the entity before retrying."
                : "Taiga returned invalid JSON.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new TaigaRequestException(write
                ? "Taiga transport failure; the write may already have applied. Read the entity before retrying."
                : "Taiga transport failure.");
        }
    }

    private static async Task<JsonDocument> ReadBoundedJsonAsync(
        Stream stream, long? declaredLength, int maximum, CancellationToken cancellationToken)
    {
        if (declaredLength > maximum)
            throw new TaigaRequestException("Taiga response exceeds the supported size.");

        // Enforce the limit even for chunked responses and never parse a truncated prefix.
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maximum - (int)body.Length + 1)), cancellationToken);
            if (count == 0) break;
            if (body.Length + count > maximum)
                throw new TaigaRequestException("Taiga response exceeds the supported size.");
            body.Write(buffer, 0, count);
        }

        if (declaredLength.HasValue && body.Length != declaredLength)
            throw new TaigaRequestException("Taiga returned an incomplete response.");
        cancellationToken.ThrowIfCancellationRequested();
        return JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
    }

    private static bool IsHttpTimeout(OperationCanceledException exception, CancellationToken cancellationToken)
        => !cancellationToken.IsCancellationRequested &&
           exception is TaskCanceledException &&
           exception.InnerException is TimeoutException;

    private async Task<HttpResponseMessage> SendDownloadRequestAsync(
        HttpClient http,
        HttpRequestMessage request,
        bool useAuthentication,
        CancellationToken cancellationToken)
        => useAuthentication
            ? await auth.SendAsync(http, request, cancellationToken)
            : await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    private static async Task<long> WriteDownloadAsync(
        HttpResponseMessage response,
        string temporaryPath,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(
            temporaryPath,
            FileMode.Open,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            options: FileOptions.SequentialScan);

        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0) break;
            total = checked(total + read);
            if (total > maximumBytes)
                throw new TaigaRequestException($"attachment exceeds the configured maximum size of {maximumBytes} bytes.");
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        await target.FlushAsync(cancellationToken);
        return total;
    }

    private static string CreateTemporaryPath(string destinationPath)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        var fileName = Path.GetFileName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("destination must identify a file in an existing directory.", nameof(destinationPath));

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = Path.Combine(directory, $".{fileName}.{Guid.NewGuid():N}.download");
            try
            {
                using var reservation = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return candidate;
            }
            catch (IOException) when (attempt < 9) { }
        }

        throw new TaigaRequestException("attachment download could not create a temporary destination file.");
    }

    private static Uri ResolveRedirect(Uri currentUri, Uri location)
    {
        var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
        if (!IsHttpScheme(nextUri) || string.IsNullOrEmpty(nextUri.Host) || !string.IsNullOrEmpty(nextUri.UserInfo))
            throw new TaigaRequestException("Taiga attachment returned an unsupported redirect URL.");

        return nextUri;
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.Moved or
            HttpStatusCode.Redirect or
            HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect;

    private static bool IsHttpScheme(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
           string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception) { }
    }

    internal static async Task EnsureSuccessAsync(
        HttpResponseMessage response, CancellationToken cancellationToken, Func<JsonElement, bool>? confirmsAbsence = null,
        bool versionedWrite = false)
    {
        if (response.IsSuccessStatusCode) return;
        // These statuses establish rejection even if reading the error body would fail.
        if (versionedWrite && response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TaigaRequestException($"Taiga HTTP {(int)response.StatusCode}: conflict.", response.StatusCode)
            {
                IsVersionConflict = true
            };
        }
        // Bound bytes read, and never echo arbitrary upstream text (which can contain secrets).
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var bytes = new byte[4096];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(count), cancellationToken);
            if (read == 0) break;
            count += read;
        }
        var details = new List<string>();
        var isDuplicateRelationship = false;
        var missing = false;
        var versionRejected = false;
        try
        {
            using var doc = JsonDocument.Parse(bytes.AsMemory(0, count));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                string[] fields = ["version", "subject", "project", "status", "type", "priority", "severity", "assigned_to", "tags", "description", "milestone", "comment", "color", "epic", "user_story", "order"];
                foreach (var field in fields)
                    if (doc.RootElement.TryGetProperty(field, out _)) details.Add($"{field}: rejected");
                if (doc.RootElement.TryGetProperty("detail", out var detail) &&
                    detail.ValueKind == JsonValueKind.String &&
                    detail.GetString()!.Contains("version", StringComparison.OrdinalIgnoreCase))
                {
                    details.Add("version conflict");
                    versionRejected = true;
                }
                versionRejected |= doc.RootElement.TryGetProperty("version", out _);

                isDuplicateRelationship = response.StatusCode == HttpStatusCode.BadRequest &&
                    IsDuplicateRelationshipError(doc.RootElement);
                // Authentication, proxy errors and truncated bodies cannot establish absence.
                missing = confirmsAbsence is not null && response.StatusCode == HttpStatusCode.NotFound &&
                    string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) &&
                    count < bytes.Length &&
                    (response.Content.Headers.ContentLength is not long length || length == count) &&
                    confirmsAbsence(doc.RootElement);
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { } // Invalid string encoding in an error field.
        var category = response.StatusCode switch
        {
            HttpStatusCode.BadRequest => "validation failed",
            HttpStatusCode.Unauthorized => "authentication rejected",
            HttpStatusCode.Forbidden => "permission denied",
            HttpStatusCode.NotFound => "resource not found",
            HttpStatusCode.Conflict => "conflict",
            HttpStatusCode.TooManyRequests => "rate limited",
            _ => "upstream failure"
        };
        throw new TaigaRequestException($"Taiga HTTP {(int)response.StatusCode}: {category}" +
            (details.Count == 0 ? "." : $" ({string.Join("; ", details)})."), response.StatusCode, isDuplicateRelationship)
        {
            IsMissingResource = missing,
            IsVersionConflict = versionedWrite && response.StatusCode == HttpStatusCode.BadRequest && versionRejected
        };
    }

    private static bool IsDuplicateRelationshipError(JsonElement root)
    {
        // A successful read-back must never hide a separate validation failure.
        if (root.GetPropertyCount() != 1)
            return false;

        var error = root.EnumerateObject().First();
        if (error.Name is not ("non_field_errors" or "__all__" or "epic" or "user_story"))
            return false;

        var value = error.Value;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1)
            value = value[0];
        if (value.ValueKind != JsonValueKind.String)
            return false;

        // Django uses display labels for the same pair that the API names by wire field.
        var message = value.GetString()!.Trim();
        return message.Equals("The fields epic, user_story must make a unique set.", StringComparison.OrdinalIgnoreCase) ||
               message.Equals("The fields user_story, epic must make a unique set.", StringComparison.OrdinalIgnoreCase) ||
               message.Equals("Related user story with this User story and Epic already exists.", StringComparison.OrdinalIgnoreCase) ||
               message.Equals("Related user story with this Epic and User story already exists.", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record TaigaDownloadResult(string DestinationPath, long BytesWritten);
