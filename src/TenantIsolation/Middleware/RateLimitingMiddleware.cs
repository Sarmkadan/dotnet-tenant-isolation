#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using TenantIsolation.Constants;
using TenantIsolation.Models;

namespace TenantIsolation.Middleware;

/// <summary>
/// Middleware for rate limiting to prevent abuse and excessive resource consumption
/// Implements sliding window rate limiting per tenant and IP address
/// Protects against DoS attacks and ensures fair resource distribution
/// </summary>
public class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly RateLimitOptions _options;
    private readonly ConcurrentDictionary<string, RateLimitBucket> _buckets;
    private long _lastCleanupTicks;

    private const string HealthPath = "/health";
    private const string TenantIdKey = "TenantId";
    private const string AnonymousTenantId = "anonymous";
    private const string UnknownIp = "unknown";
    private const string RetryAfterHeader = "Retry-After";
    private const string RateLimitLimitHeader = "X-RateLimit-Limit";
    private const string RateLimitRemainingHeader = "X-RateLimit-Remaining";
    private const string RateLimitResetHeader = "X-RateLimit-Reset";
    private const string JsonContentType = "application/json";
    private const string RateLimitExceededCode = "RATE_LIMIT_EXCEEDED";
    private const int BucketCleanupThreshold = 1_000;
    private const int RateLimitWindowMinutes = 1;
    private const string RoundTripDateTimeFormat = "O";
    private const string RateLimitExceededMessage = "Too many requests. Please try again later.";
    private const string RequestReceivedLogMessage = "InvokeAsync called with {ContextPath}";
    private const string RequestFinishedLogMessage = "InvokeAsync finished for {ContextPath}";
    private const string RateLimitExceededLogMessage = "Rate limit exceeded for {Key}. Requests: {Requests}, Limit: {Limit}";

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the request pipeline.</param>
    /// <param name="logger">The logger used to record rate-limiting activity.</param>
    /// <param name="options">The rate-limiting options, or <see langword="null"/> to use the defaults.</param>
    public RateLimitingMiddleware(RequestDelegate next, ILogger<RateLimitingMiddleware> logger, RateLimitOptions? options = null)
    {
        _next = next;
        _logger = logger;
        _options = options ?? new RateLimitOptions();
        _buckets = new ConcurrentDictionary<string, RateLimitBucket>();
    }

    /// <summary>
    /// Check rate limits and enforce them
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        _logger.LogDebug(RequestReceivedLogMessage, context.Request.Path);

        // Rate limiting disabled in options - pass every request through
        if (!_options.Enabled)
        {
            await _next(context);
            return;
        }

        // Skip rate limiting for health check endpoints
        if (context.Request.Path.StartsWithSegments(HealthPath))
        {
            await _next(context);
            return;
        }

        var tenantId = context.Items.ContainsKey(TenantIdKey) ? context.Items[TenantIdKey]?.ToString() : AnonymousTenantId;
        var remoteIp = context.Connection.RemoteIpAddress?.ToString() ?? UnknownIp;
        var key = $"{tenantId}:{remoteIp}";

        var requestsPerMinute = ResolveRequestsPerMinute(context);

        CleanupExpiredBuckets();
        var bucket = _buckets.GetOrAdd(key, _ => new RateLimitBucket(requestsPerMinute));
        var state = bucket.TryConsumeToken();

        // Check if rate limit exceeded
        if (!state.Allowed)
        {
            _logger.LogWarning(RateLimitExceededLogMessage,
                key, state.RequestCount, requestsPerMinute);

            context.Response.StatusCode = (int)HttpStatusCode.TooManyRequests;
            context.Response.Headers[RetryAfterHeader] = _options.RetryAfterSeconds.ToString();
            context.Response.ContentType = JsonContentType;

            var errorMessage = new { code = RateLimitExceededCode, message = RateLimitExceededMessage };
            var json = System.Text.Json.JsonSerializer.Serialize(errorMessage);
            await context.Response.WriteAsync(json);
            return;
        }

        // Add rate limit headers to response
        if (!context.Response.HasStarted)
        {
            context.Response.Headers[RateLimitLimitHeader] = requestsPerMinute.ToString();
            context.Response.Headers[RateLimitRemainingHeader] = state.RemainingTokens.ToString();
            context.Response.Headers[RateLimitResetHeader] = state.ResetTime.ToString(RoundTripDateTimeFormat);
        }

        await _next(context);
        _logger.LogDebug(RequestFinishedLogMessage, context.Request.Path);
    }

    /// <summary>
    /// Returns the effective requests-per-minute limit for the request: the <see cref="RateLimitOptions.TenantOverrides"/>
    /// entry for the resolved tenant, else <see cref="RateLimitOptions.TenantLimitResolver"/>, else the global limit.
    /// </summary>
    private int ResolveRequestsPerMinute(HttpContext context)
    {
        if (!context.Items.TryGetValue(TenantConstants.CurrentTenantContextKey, out var value) || value is not Tenant tenant)
            return _options.RequestsPerMinute;

        if (_options.TenantOverrides.TryGetValue(tenant.Id, out var overrideLimit))
            return overrideLimit;

        return _options.TenantLimitResolver?.Invoke(tenant) ?? _options.RequestsPerMinute;
    }

    private void CleanupExpiredBuckets()
    {
        if (_buckets.Count <= BucketCleanupThreshold)
            return;

        // Full scans are O(n); run at most one per rate-limit window, across all concurrent requests.
        var now = DateTime.UtcNow;
        var lastCleanup = Interlocked.Read(ref _lastCleanupTicks);
        if (now.Ticks - lastCleanup < TimeSpan.FromMinutes(RateLimitWindowMinutes).Ticks)
            return;
        if (Interlocked.CompareExchange(ref _lastCleanupTicks, now.Ticks, lastCleanup) != lastCleanup)
            return;

        foreach (var bucket in _buckets)
        {
            if (bucket.Value.IsExpired(now))
                _buckets.TryRemove(bucket.Key, out _);
        }
    }

    /// <summary>
    /// Rate limit bucket using sliding window algorithm
    /// Tracks requests within a time window
    /// </summary>
    private class RateLimitBucket
    {
        private readonly int _maxRequests;
        private readonly Queue<DateTime> _requestTimestamps;
        private readonly object _lockObject = new();
        private DateTime _resetTime;

        /// <summary>
        /// Initializes a new instance of the <see cref="RateLimitBucket"/> class.
        /// </summary>
        /// <param name="maxRequests">The maximum number of requests permitted in the window.</param>
        public RateLimitBucket(int maxRequests)
        {
            _maxRequests = maxRequests;
            _requestTimestamps = new Queue<DateTime>();
            _resetTime = DateTime.UtcNow.AddMinutes(RateLimitWindowMinutes);
        }

        /// <summary>
        /// Returns <see langword="true"/> when the bucket's window has ended at or before <paramref name="now"/>.
        /// </summary>
        /// <param name="now">The UTC time to compare against.</param>
        public bool IsExpired(DateTime now)
        {
            lock (_lockObject)
            {
                return _resetTime <= now;
            }
        }

        /// <summary>
        /// Try to consume a token from the bucket.
        /// Uses sliding window: removes requests older than 1 minute.
        /// The returned state is captured inside the same lock as the consumption,
        /// so count, remaining tokens and reset time are mutually consistent.
        /// </summary>
        /// <returns>The outcome of the attempt along with the bucket state at that moment.</returns>
        public RateLimitState TryConsumeToken()
        {
            lock (_lockObject)
            {
                var now = DateTime.UtcNow;
                var windowStart = now.AddMinutes(-RateLimitWindowMinutes);

                // Remove requests outside the window
                while (_requestTimestamps.Count > 0 && _requestTimestamps.Peek() < windowStart)
                    _requestTimestamps.Dequeue();

                // Check if under limit
                var allowed = _requestTimestamps.Count < _maxRequests;
                if (allowed)
                {
                    _requestTimestamps.Enqueue(now);
                    _resetTime = now.AddMinutes(RateLimitWindowMinutes);
                }

                var requestCount = _requestTimestamps.Count;
                return new RateLimitState(
                    allowed,
                    requestCount,
                    Math.Max(0, _maxRequests - requestCount),
                    _resetTime);
            }
        }

        /// <summary>
        /// Snapshot of a bucket taken under its lock during <see cref="TryConsumeToken"/>.
        /// </summary>
        /// <param name="Allowed">Whether the request was admitted.</param>
        /// <param name="RequestCount">Requests recorded in the window, including this one when admitted.</param>
        /// <param name="RemainingTokens">Requests still admissible in the window; never negative.</param>
        /// <param name="ResetTime">UTC time at which the window resets.</param>
        public readonly record struct RateLimitState(bool Allowed, int RequestCount, int RemainingTokens, DateTime ResetTime);
    }
}

/// <summary>
/// Rate limiting configuration options
/// </summary>
public class RateLimitOptions
{
    private const int DefaultRequestsPerMinute = 60;
    private const int DefaultRetryAfterSeconds = 60;

    /// <summary>
    /// Maximum requests per minute per tenant/IP
    /// </summary>
    public int RequestsPerMinute { get; set; } = DefaultRequestsPerMinute;

    /// <summary>
    /// Requests-per-minute limits for specific tenants, keyed by <see cref="Tenant.Id"/>. An entry replaces
    /// <see cref="RequestsPerMinute"/> and <see cref="TenantLimitResolver"/> for that tenant. Read on every request,
    /// so it must not be modified while requests are being processed.
    /// </summary>
    public Dictionary<Guid, int> TenantOverrides { get; set; } = new();

    /// <summary>
    /// Derives a requests-per-minute limit from the resolved tenant (for example from its <see cref="Tenant.PlanId"/>).
    /// Return <see langword="null"/> to fall back to <see cref="RequestsPerMinute"/>. Invoked on every request from a
    /// tenant without a <see cref="TenantOverrides"/> entry, so it should be cheap and must not throw. Code-only: it cannot
    /// be bound from configuration.
    /// </summary>
    public Func<Tenant, int?>? TenantLimitResolver { get; set; }

    /// <summary>
    /// Seconds to wait before retry (sent in Retry-After header)
    /// </summary>
    public int RetryAfterSeconds { get; set; } = DefaultRetryAfterSeconds;

    /// <summary>
    /// Whether to enable rate limiting
    /// </summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Extension method to register rate limiting middleware
/// </summary>
public static class RateLimitingMiddlewareExtensions
{
    /// <summary>
    /// Adds the rate-limiting middleware to the application's request pipeline.
    /// </summary>
    /// <param name="builder">The application builder.</param>
    /// <param name="options">The rate-limiting options, or <see langword="null"/> to use the defaults.</param>
    /// <returns>The application builder.</returns>
    public static IApplicationBuilder UseRateLimiting(this IApplicationBuilder builder, RateLimitOptions? options = null)
    {
        return builder.UseMiddleware<RateLimitingMiddleware>(options ?? new RateLimitOptions());
    }
}
