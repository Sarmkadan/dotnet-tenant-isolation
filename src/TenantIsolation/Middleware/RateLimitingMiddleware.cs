#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;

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
        _logger.LogInformation(RequestReceivedLogMessage, context.Request.Path);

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

        CleanupExpiredBuckets();
        var bucket = _buckets.GetOrAdd(key, _ => new RateLimitBucket(_options.RequestsPerMinute));

        // Check if rate limit exceeded
        if (!bucket.TryConsumeToken())
        {
            _logger.LogWarning(RateLimitExceededLogMessage,
                key, bucket.RequestCount, _options.RequestsPerMinute);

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
            context.Response.Headers[RateLimitLimitHeader] = _options.RequestsPerMinute.ToString();
            context.Response.Headers[RateLimitRemainingHeader] = bucket.RemainingTokens.ToString();
            context.Response.Headers[RateLimitResetHeader] = bucket.ResetTime.ToString(RoundTripDateTimeFormat);
        }

        await _next(context);
        _logger.LogInformation(RequestFinishedLogMessage, context.Request.Path);
    }

    private void CleanupExpiredBuckets()
    {
        if (_buckets.Count <= BucketCleanupThreshold)
            return;

        var now = DateTime.UtcNow;
        foreach (var bucket in _buckets)
        {
            if (bucket.Value.ResetTime <= now)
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

        /// <summary>
        /// Gets the number of requests currently recorded in the bucket.
        /// </summary>
        public int RequestCount => _requestTimestamps.Count;

        /// <summary>
        /// Gets the time at which the current rate-limit window resets.
        /// </summary>
        public DateTime ResetTime { get; private set; }

        /// <summary>
        /// Gets the number of requests remaining before the rate limit is reached.
        /// </summary>
        public int RemainingTokens => Math.Max(0, _maxRequests - RequestCount);

        /// <summary>
        /// Initializes a new instance of the <see cref="RateLimitBucket"/> class.
        /// </summary>
        /// <param name="maxRequests">The maximum number of requests permitted in the window.</param>
        public RateLimitBucket(int maxRequests)
        {
            _maxRequests = maxRequests;
            _requestTimestamps = new Queue<DateTime>();
            ResetTime = DateTime.UtcNow.AddMinutes(RateLimitWindowMinutes);
        }

        /// <summary>
        /// Try to consume a token from the bucket
        /// Uses sliding window: removes requests older than 1 minute
        /// </summary>
        public bool TryConsumeToken()
        {
            lock (_lockObject)
            {
                var now = DateTime.UtcNow;
                var windowStart = now.AddMinutes(-RateLimitWindowMinutes);

                // Remove requests outside the window
                while (_requestTimestamps.Count > 0 && _requestTimestamps.Peek() < windowStart)
                    _requestTimestamps.Dequeue();

                // Check if under limit
                if (_requestTimestamps.Count < _maxRequests)
                {
                    _requestTimestamps.Enqueue(now);
                    ResetTime = now.AddMinutes(RateLimitWindowMinutes);
                    return true;
                }

                return false;
            }
        }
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
