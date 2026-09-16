# Rate-limiting middleware

`RateLimitingMiddleware` applies an in-memory, one-minute sliding-window rate limit to incoming HTTP requests. Limits are tracked independently for each tenant and client IP pair.

## Registration and pipeline placement

Add the middleware with `UseRateLimiting` and optionally supply `RateLimitOptions`:

```csharp
using TenantIsolation.Middleware;

app.UseMiddleware<TenantResolutionMiddleware>();
app.UseRateLimiting(new RateLimitOptions
{
    RequestsPerMinute = 120,
    RetryAfterSeconds = 30
});
```

Place tenant resolution, or another component that sets `HttpContext.Items["TenantId"]`, before rate limiting when each tenant should receive independent buckets. If rate limiting runs first, requests are assigned to the `anonymous` tenant instead.

`UseTenantIsolationPhase2Middleware()` also registers `RateLimitingMiddleware`, but its current pipeline order places rate limiting before `TenantResolutionMiddleware`. Requests using that aggregate registration are therefore keyed as anonymous unless an earlier component has already populated `HttpContext.Items["TenantId"]`.

## Bucket key and per-tenant limits

The middleware constructs a bucket key from:

- The value of `HttpContext.Items["TenantId"]`, converted to a string. A missing key uses `anonymous`; a present key whose value is `null` results in an empty tenant portion.
- `HttpContext.Connection.RemoteIpAddress`. A missing address uses `unknown`.

The resulting key has the form `<tenant>:<IP address>`. Consequently, the same tenant receives separate buckets for different client IP addresses, and different tenants receive separate buckets even when they use the same IP address.

`RequestsPerMinute` is one application-wide setting applied when each bucket is created; the middleware does not accept different configured limits for individual tenants. Buckets and counters are local to a middleware instance, so they are not shared between application processes or servers and are lost when the process restarts.

## Sliding-window algorithm

Each bucket stores the UTC timestamp of every accepted request. For each non-health request, the middleware:

1. Finds or creates the bucket for the tenant/IP key.
2. Removes timestamps strictly older than one minute.
3. Accepts the request when the number of retained timestamps is less than `RequestsPerMinute`, then records the current timestamp.
4. Rejects the request when the retained timestamp count is already at the limit. Rejected requests are not added to the queue.

Access to an individual timestamp queue is protected by a lock, while the collection of buckets is a `ConcurrentDictionary`. Different keys can therefore be processed independently, and concurrent requests for the same key cannot consume the same remaining slot.

After an accepted request, the bucket's `ResetTime` is set to one minute after that request. This value is exposed in the response as informational metadata; because the request timestamps form a sliding window, capacity may become available earlier as the oldest timestamps expire.

Bucket cleanup is attempted during request processing only after the dictionary contains more than 1,000 entries. At that point, entries whose recorded `ResetTime` has passed are removed.

## Successful requests

An accepted request continues to the next middleware. Before doing so, provided the response has not already started, rate-limit metadata is added:

| Header | Value |
| --- | --- |
| `X-RateLimit-Limit` | The configured `RequestsPerMinute` value. |
| `X-RateLimit-Remaining` | The limit minus the accepted requests currently retained in the bucket, with a minimum of zero. |
| `X-RateLimit-Reset` | The bucket's `ResetTime`, formatted as an ISO 8601 round-trip timestamp. |

These headers are set before the downstream pipeline runs. Downstream middleware or the endpoint can change them.

## Limit-exceeded response

When a bucket has reached its limit, the middleware does not call the next component. It returns:

- HTTP status `429 Too Many Requests`.
- Content type `application/json`.
- `Retry-After` set to the configured `RetryAfterSeconds` value.
- The following JSON body:

```json
{"code":"RATE_LIMIT_EXCEEDED","message":"Too many requests. Please try again later."}
```

The `Retry-After` value is configuration-driven; it is not calculated from the oldest timestamp in the bucket. The normal `X-RateLimit-*` headers are not added to the rejected response.

## Health-check bypass

Paths matched by `Request.Path.StartsWithSegments("/health")` bypass bucket lookup and counting, receive no rate-limit headers from this middleware, and proceed directly to the next component. This includes `/health` and child paths such as `/health/ready`, but not paths such as `/healthcheck`.

## Configuration

| Option | Default | Behavior |
| --- | --- | --- |
| `RequestsPerMinute` | `60` | Maximum accepted requests in the preceding one-minute window for each tenant/IP bucket. |
| `RetryAfterSeconds` | `60` | Literal value returned in the `Retry-After` header after rejection. |
| `Enabled` | `true` | Present on `RateLimitOptions`, but the current middleware does not read it. Setting it to `false` does not disable rate limiting. |

To omit rate limiting, do not register this middleware in the request pipeline.
