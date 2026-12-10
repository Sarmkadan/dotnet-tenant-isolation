#nullable enable

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TenantIsolation.Integration;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Tests that the tenant-aware HTTP client factory sends each request's own correlation ID
/// and is safe to call concurrently.
/// </summary>
public class HttpClientFactoryTests
{
    private const string ClientName = "downstream";
    private const string RequestUrl = "https://downstream.example.test/resource";
    private const string CorrelationHeader = "X-Correlation-ID";

    private readonly RecordingHandler _handler = new();
    private readonly ServiceProvider _provider;
    private readonly IHttpContextAccessor _accessor;

    public HttpClientFactoryTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddTenantIsolationHttpClientFactory();
        services.ConfigureHttpClientDefaults(builder =>
            builder.ConfigurePrimaryHttpMessageHandler(() => _handler));

        _provider = services.BuildServiceProvider();
        _accessor = _provider.GetRequiredService<IHttpContextAccessor>();
    }

    [Fact]
    public async Task GetNamedClient_UnderDifferentHttpContexts_SendsEachRequestsCorrelationId()
    {
        using var scope = _provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<TenantIsolation.Integration.IHttpClientFactory>();

        _accessor.HttpContext = CreateContext("first-request");
        var first = factory.GetNamedClient(ClientName);
        await first.GetAsync(RequestUrl);

        _accessor.HttpContext = CreateContext("second-request");
        var second = factory.GetNamedClient(ClientName);
        await second.GetAsync(RequestUrl);

        // The client created during the first request must not keep sending its correlation ID.
        await first.GetAsync(RequestUrl);

        second.Should().NotBeSameAs(first);
        _handler.CorrelationIds.ToArray().Should().Equal("first-request", "second-request", "second-request");
    }

    [Fact]
    public async Task GetNamedClient_CalledConcurrently_DoesNotThrow()
    {
        using var scope = _provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<TenantIsolation.Integration.IHttpClientFactory>();
        _accessor.HttpContext = CreateContext("parallel-request");

        const int workerCount = 50;
        var clients = new ConcurrentBag<HttpClient>();

        var tasks = Enumerable.Range(0, workerCount).Select(_ => Task.Run(async () =>
        {
            var client = factory.GetNamedClient(ClientName);
            clients.Add(client);
            await client.GetAsync(RequestUrl);
        })).ToArray();

        var act = async () => await Task.WhenAll(tasks);

        await act.Should().NotThrowAsync();
        clients.Should().HaveCount(workerCount);
        _handler.CorrelationIds.Should().HaveCount(workerCount);
        _handler.CorrelationIds.Should().OnlyContain(id => id == "parallel-request");
    }

    private static DefaultHttpContext CreateContext(string correlationId)
    {
        var context = new DefaultHttpContext();
        context.Items["CorrelationId"] = correlationId;
        return context;
    }

    /// <summary>
    /// Stands in for the network: records the correlation header of each request and answers 200 OK.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public ConcurrentQueue<string?> CorrelationIds { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var value = request.Headers.TryGetValues(CorrelationHeader, out var values)
                ? values.SingleOrDefault()
                : null;
            CorrelationIds.Enqueue(value);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
