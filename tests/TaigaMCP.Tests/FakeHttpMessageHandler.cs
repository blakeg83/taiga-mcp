using TaigaMCP.Api;
using TaigaMCP.Config;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace TaigaMCP.Tests;

public sealed record RecordedHttpRequest(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, string[]> Headers,
    string Body)
{
    public byte[] BodyBytes { get; init; } = [];
}

public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly List<FakeRoute> _routes = [];
    private readonly ConcurrentQueue<RecordedHttpRequest> _requests = [];

    public IReadOnlyList<RecordedHttpRequest> Requests => _requests.ToArray();
    public bool IsDisposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) IsDisposed = true;
        base.Dispose(disposing);
    }

    public FakeHttpMessageHandler AddJsonRoute(
        HttpMethod method,
        string path,
        string json,
        HttpStatusCode statusCode = HttpStatusCode.OK,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        return AddRoute(method, path, _ => CreateResponse(statusCode, json, headers));
    }

    public FakeHttpMessageHandler AddTextRoute(
        HttpMethod method,
        string path,
        string text,
        HttpStatusCode statusCode = HttpStatusCode.OK,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        return AddRoute(method, path, _ => CreateResponse(statusCode, text, headers));
    }

    public FakeHttpMessageHandler AddExceptionRoute(
        HttpMethod method,
        string path,
        Exception exception)
    {
        return AddRoute(method, path, _ => throw exception);
    }

    public FakeHttpMessageHandler AddRoute(
        HttpMethod method,
        string path,
        Func<RecordedHttpRequest, HttpResponseMessage> responder)
    {
        _routes.Add(new FakeRoute(method, path, responder));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var bodyBytes = request.Content is null
            ? []
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var body = Encoding.UTF8.GetString(bodyBytes);
        var headers = request.Headers
            .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.SelectMany(pair => pair.Value).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var recorded = new RecordedHttpRequest(request.Method, request.RequestUri!, headers, body)
        {
            BodyBytes = bodyBytes
        };
        _requests.Enqueue(recorded);

        var route = _routes.FirstOrDefault(candidate => candidate.Matches(recorded));
        if (route is null)
        {
            throw new InvalidOperationException($"No fake HTTP route matched {recorded.Method} {recorded.Uri.PathAndQuery}.");
        }

        return route.Responder(recorded);
    }

    private static HttpResponseMessage CreateResponse(
        HttpStatusCode statusCode,
        string body,
        IReadOnlyDictionary<string, string>? headers)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (headers is not null)
        {
            foreach (var header in headers)
            {
                response.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return response;
    }

    private sealed record FakeRoute(
        HttpMethod Method,
        string Path,
        Func<RecordedHttpRequest, HttpResponseMessage> Responder)
    {
        public bool Matches(RecordedHttpRequest request)
            => request.Method == Method &&
               string.Equals(request.Uri.AbsolutePath, Path, StringComparison.OrdinalIgnoreCase);
    }
}

// The fixture owns authentication and the shared handler. Each transport call
// owns its factory client, which must leave that handler available for reuse.
internal sealed class TaigaTestClient : IDisposable
{
    public const string BaseUrl = "https://fake.taiga.test/api/v1/";
    public const string Token = "synthetic-token";

    private readonly HttpMessageHandler _handler;
    private readonly AuthClient _auth;

    public TaigaTransport Transport { get; }

    public static TaigaTestClient Create(HttpMessageHandler handler) => new(handler);

    private TaigaTestClient(HttpMessageHandler handler)
    {
        _handler = handler;
        if (handler is FakeHttpMessageHandler fake)
            fake.AddJsonRoute(
                HttpMethod.Post,
                "/api/v1/auth",
                $"{{\"auth_token\":\"{Token}\",\"refresh\":\"synthetic-refresh\"}}");

        var options = Microsoft.Extensions.Options.Options.Create(new TaigaOptions
        {
            BaseUrl = BaseUrl,
            Username = "synthetic-user",
            Password = "synthetic-password"
        });
        _auth = new AuthClient(options, Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthClient>.Instance);
        Transport = new TaigaTransport(new TestHttpClientFactory(handler), _auth);
    }

    public void Dispose()
    {
        _auth.Dispose();
        _handler.Dispose();
    }
}

public sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        var client = new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri(TaigaTestClient.BaseUrl) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }
}
