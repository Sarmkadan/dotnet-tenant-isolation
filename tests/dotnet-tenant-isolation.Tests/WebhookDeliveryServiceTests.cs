#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TenantIsolation.Integration;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Tests that webhook deliveries sign the exact body bytes sent, and that retries reuse them.
/// </summary>
public class WebhookDeliveryServiceTests
{
    private const string Secret = "test-webhook-secret";
    private const string EndpointUrl = "https://hooks.example.test/receive";
    private const string EventId = "evt-42";
    private const string EventType = "tenant.created";

    private readonly Mock<TenantIsolation.Integration.IHttpClientFactory> _mockHttpClientFactory;
    private readonly ScriptedHttpMessageHandler _handler;
    private readonly RecordingTimeProvider _timeProvider;
    private readonly WebhookDeliveryService _sut;
    private readonly Guid _tenantId;

    /// <summary>
    /// Initializes the service under test with a scripted HTTP handler and a recording time provider.
    /// </summary>
    public WebhookDeliveryServiceTests()
    {
        _handler = new ScriptedHttpMessageHandler();
        _timeProvider = new RecordingTimeProvider();
        _tenantId = Guid.NewGuid();

        _mockHttpClientFactory = new Mock<TenantIsolation.Integration.IHttpClientFactory>();
        _mockHttpClientFactory
            .Setup(factory => factory.CreateClient(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(() => new HttpClient(_handler, disposeHandler: false));

        _sut = new WebhookDeliveryService(
            _mockHttpClientFactory.Object,
            NullLogger<WebhookDeliveryService>.Instance,
            _timeProvider);
    }

    [Fact]
    public async Task DeliverAsync_FirstAttempt_SignatureMatchesSentBodyBytes()
    {
        _handler.Enqueue(HttpStatusCode.OK);

        var result = await _sut.DeliverAsync(CreatePayload(), CreateEndpoint(maxRetries: 0));

        result.IsSuccess.Should().BeTrue();
        _handler.Requests.Should().ContainSingle();

        var attempt = _handler.Requests[0];
        attempt.Signature.Should().NotBeNullOrEmpty();
        attempt.Signature.Should().Be(ComputeHmacSha256Hex(attempt.Body, Secret));
        Encoding.UTF8.GetString(attempt.Body).Should().NotContain(attempt.Signature!,
            "the signature travels only in the X-Signature header, not in the signed body");
    }

    [Fact]
    public async Task DeliverAsync_RetryAfter503_SendsSameSignedBodyAndCorrelationHeaders()
    {
        _handler.Enqueue(HttpStatusCode.ServiceUnavailable);
        _handler.Enqueue(HttpStatusCode.OK);

        var result = await _sut.DeliverAsync(
            CreatePayload(),
            CreateEndpoint(maxRetries: 1, baseDelayMilliseconds: 1));

        result.IsSuccess.Should().BeTrue();
        result.RetryCount.Should().Be(1);
        _handler.Requests.Should().HaveCount(2);

        var initial = _handler.Requests[0];
        var retry = _handler.Requests[1];

        retry.Body.Should().Equal(initial.Body, "retries must send the same body bytes as the first attempt");
        retry.Signature.Should().Be(initial.Signature);
        retry.Signature.Should().Be(ComputeHmacSha256Hex(retry.Body, Secret));

        retry.EventId.Should().Be(EventId);
        retry.EventType.Should().Be(EventType);
        retry.TenantId.Should().Be(_tenantId.ToString());

        _timeProvider.Delays.Should().ContainSingle()
            .Which.Should().Be(TimeSpan.FromMilliseconds(1), "backoff must be scheduled on the injected TimeProvider");
    }

    private WebhookPayload CreatePayload() => new()
    {
        EventId = EventId,
        EventType = EventType,
        TenantId = _tenantId,
        Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        Data = new { name = "acme" }
    };

    private static WebhookEndpoint CreateEndpoint(int maxRetries = 0, int baseDelayMilliseconds = 1000) => new()
    {
        Url = EndpointUrl,
        Secret = Secret,
        MaxRetries = maxRetries,
        BaseDelayMilliseconds = baseDelayMilliseconds
    };

    private static string ComputeHmacSha256Hex(byte[] body, string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    /// <summary>
    /// What the fake server received for one delivery attempt.
    /// </summary>
    private sealed record CapturedRequest(
        byte[] Body,
        string? Signature,
        string? EventId,
        string? EventType,
        string? TenantId);

    /// <summary>
    /// Returns the queued status codes in order and records every request it receives.
    /// </summary>
    private sealed class ScriptedHttpMessageHandler : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _statusCodes = new();

        public List<CapturedRequest> Requests { get; } = new();

        public void Enqueue(HttpStatusCode statusCode) => _statusCodes.Enqueue(statusCode);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = request.Content ?? throw new InvalidOperationException("Webhook request has no content.");
            var body = await content.ReadAsByteArrayAsync(cancellationToken);

            Requests.Add(new CapturedRequest(
                body,
                GetHeader(content.Headers, "X-Signature"),
                GetHeader(content.Headers, "X-Event-Id"),
                GetHeader(content.Headers, "X-Event-Type"),
                GetHeader(content.Headers, "X-Tenant-Id")));

            var statusCode = _statusCodes.Dequeue();
            return new HttpResponseMessage(statusCode) { Content = new StringContent("response") };
        }

        private static string? GetHeader(HttpHeaders headers, string name) =>
            headers.TryGetValues(name, out var values) ? values.Single() : null;
    }

    /// <summary>
    /// Time provider that records the delay of every timer created through it.
    /// </summary>
    private sealed class RecordingTimeProvider : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
