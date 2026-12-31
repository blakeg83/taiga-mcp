using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaigaMCP.Api;
using TaigaMCP.Caching;
using TaigaMCP.Config;
using Xunit;

namespace TaigaMCP.Tests;

public sealed class MetadataCacheTests
{
    private static IssueMetadataCache Create(HttpMessageHandler handler, TimeProvider? clock = null)
    {
        var options = Options.Create(new TaigaOptions { Username = "synthetic", Password = "synthetic", MetadataTtlSeconds = 300 });
        return new IssueMetadataCache(new TaigaTransport(new TestHttpClientFactory(handler),
            new AuthClient(options, NullLogger<AuthClient>.Instance)), options, clock);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(256)]
    public async Task WarmLookup_HasConstantClockBudgetAndNoHttp(int occupancy)
    {
        using var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issue-statuses", """[{"id":1,"name":"Ready"}]""");
        var clock = new ManualClock();
        var cache = Create(handler.AddJsonRoute(HttpMethod.Post, "/api/v1/auth", """{"auth_token":"t"}"""), clock);
        for (var id = 1; id <= occupancy; id++)
            await cache.GetStatusesAsync(id);

        var before = clock.Reads;
        Assert.Equal("Ready", (await cache.GetStatusesAsync(1))[1]);
        Assert.InRange(clock.Reads - before, 1, 3);
        Assert.Equal(occupancy + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task WarmIssueListAtCapacity_OnlyRequestsIssuesAndBoundsClockReads()
    {
        var handler = new FakeHttpMessageHandler()
            .AddJsonRoute(HttpMethod.Get, "/api/v1/issues", """[{"id":42,"status":1}]""");
        foreach (var kind in new[] { "issue-statuses", "severities", "issue-types", "priorities" })
            handler.AddJsonRoute(HttpMethod.Get, $"/api/v1/{kind}", """[{"id":1,"name":"Ready"}]""");
        var (http, auth) = TaigaTestClient.Create(handler);
        using (http)
        {
            var clock = new ManualClock();
            var transport = new TaigaTransport(new TestHttpClientFactory(handler), auth);
            var cache = new IssueMetadataCache(transport, clock: clock);
            var api = new IssueApi(transport, cache);
            await api.ListIssuesAsync(1, 1);
            for (var id = 2; id <= 253; id++)
                await cache.GetStatusesAsync(id);

            var before = clock.Reads;
            var count = handler.Requests.Count;
            var issue = Assert.Single(await api.ListIssuesAsync(1, 2));
            Assert.Equal("Ready", issue.Status);
            Assert.InRange(clock.Reads - before, 4, 12);
            Assert.Equal("/api/v1/issues?project=1&page=2&status__is_closed=false",
                Assert.Single(handler.Requests.Skip(count)).Uri.PathAndQuery);
        }
    }

    [Fact]
    public async Task GetStatusesAsync_HitExpiryAndCallerMutation_UsesImmutableSnapshots()
    {
        var calls = 0;
        using var handler = new AsyncHttpHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/auth") ? AuthenticationTests.Json("{\"auth_token\":\"t\"}") :
            AuthenticationTests.Json($"[{{\"id\":1,\"name\":\"Label {++calls}\"}}]")));
        var clock = new ManualClock();
        var cache = Create(handler, clock);
        var first = await cache.GetStatusesAsync(1);
        Assert.Same(first, await cache.GetStatusesAsync(1));
        var mutableView = Assert.IsAssignableFrom<IDictionary<int, string>>(first);
        Assert.Throws<NotSupportedException>(() => mutableView[1] = "mutated");
        clock.Advance(TimeSpan.FromMinutes(5));
        var next = await cache.GetStatusesAsync(1);
        Assert.Equal("Label 2", next[1]);
        Assert.Equal("Label 1", first[1]);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GetStatusesAsync_ConcurrentLoads_CoalescesAndIsolatesProjectsAndKinds()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var handler = new AsyncHttpHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/auth")) return AuthenticationTests.Json("{\"auth_token\":\"t\"}");
            Interlocked.Increment(ref calls);
            if (request.RequestUri.PathAndQuery.EndsWith("issue-statuses?project=1"))
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return AuthenticationTests.Json("[{\"id\":1,\"name\":\"Open\"}]");
        });
        var cache = Create(handler);
        var first = cache.GetStatusesAsync(1);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var same = cache.GetStatusesAsync(1);
        await cache.GetStatusesAsync(2).WaitAsync(TimeSpan.FromSeconds(5));
        await cache.GetTypesAsync(1).WaitAsync(TimeSpan.FromSeconds(5));
        // Sweep past capacity while the loader and a waiter both pin project 1.
        for (var id = 3; id <= 257; id++)
            await cache.GetStatusesAsync(id);
        using var cancellation = new CancellationTokenSource();
        var waiter = cache.GetStatusesAsync(1, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        release.SetResult();
        Assert.Same(await first, await same);
        Assert.Equal(258, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetStatusesAsync_FailedOrCancelledLoad_AllowsRetry(bool cancel)
    {
        var calls = 0;
        using var cancellation = new CancellationTokenSource();
        using var handler = new AsyncHttpHandler((request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/auth")) return Task.FromResult(AuthenticationTests.Json("{\"auth_token\":\"t\"}"));
            if (++calls == 1)
            {
                if (cancel) { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            return Task.FromResult(AuthenticationTests.Json("[{\"id\":1,\"name\":\"Open\"}]"));
        });
        var cache = Create(handler);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetStatusesAsync(1, cancellation.Token));
        else await Assert.ThrowsAsync<TaigaRequestException>(() => cache.GetStatusesAsync(1));
        Assert.Equal("Open", (await cache.GetStatusesAsync(1))[1]);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GetStatusesAsync_ManyIdleProjects_EvictsOldEntries()
    {
        var calls = 0;
        using var handler = new AsyncHttpHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/auth") ? AuthenticationTests.Json("{\"auth_token\":\"t\"}") :
            AuthenticationTests.Json($"[{{\"id\":1,\"name\":\"{++calls}\"}}]")));
        var clock = new ManualClock();
        var cache = Create(handler, clock);
        for (var id = 1; id <= 257; id++)
        {
            await cache.GetStatusesAsync(id);
            clock.Advance(TimeSpan.FromMilliseconds(1));
        }
        Assert.Equal("2", (await cache.GetStatusesAsync(2))[1]);
        Assert.Equal("257", (await cache.GetStatusesAsync(257))[1]);
        Assert.Equal(257, calls);
        await cache.GetStatusesAsync(1);
        Assert.Equal(258, calls);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow()
        {
            Reads++;
            return _now;
        }
        public void Advance(TimeSpan duration) => _now += duration;
    }
}
