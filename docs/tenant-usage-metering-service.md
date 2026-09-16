# Tenant usage metering service

`TenantUsageMeteringService` tracks accumulated usage for named metrics on a per-tenant basis and checks that usage against tenant quota configuration. The default implementation is an in-process singleton backed by a `ConcurrentDictionary`.

## Metrics tracked

The service does not define a fixed set of metrics. Callers supply a case-sensitive `metricKey` to every operation, so keys such as `api_calls`, `storage_gb`, and `active_users` are conventions chosen by the application. A metric is identified by the combination of:

- The tenant's `Guid`.
- The metric key string.

Internally, that pair is stored as `<tenantId>:<metricKey>`. The same metric key for two tenants produces independent counters, as do two different metric keys for the same tenant. Because matching uses the supplied string without normalization, `api_calls` and `API_CALLS` are separate metrics.

Each tracked metric is represented by a `TenantUsageRecord`. The service maintains these fields directly:

| Field | Behavior |
| --- | --- |
| `TenantId` | Set when the record is first created. |
| `MetricKey` | Set to the caller-supplied key when the record is first created. |
| `CurrentValue` | Starts at the first recorded amount, or zero when `SetQuotaAsync` creates the record, and increases with subsequent recordings. |
| `QuotaLimit` | Updated only by `SetQuotaAsync`; `null` means the record has no local limit. |
| `Period` | Uses `TenantUsageRecord`'s default, currently `Monthly`. The service does not advance or automatically reset periods. |
| `PeriodStart` | Set when the record is created and replaced with the current UTC time on a manual reset. |
| `ResetAt` | Set to the current UTC time when a manual reset occurs. It is not a scheduled future reset time in this implementation. |
| `CreatedAt` | Uses the model's creation-time default. |
| `UpdatedAt` | Set to the current UTC time when usage, quota, or reset state changes. |

`UsagePercentage`, `IsQuotaExceeded`, and `IsApproachingLimit()` are calculated by `TenantUsageRecord` from `CurrentValue` and its local `QuotaLimit`; they are not separately aggregated values.

## Aggregation

`RecordUsageAsync` performs cumulative aggregation for one tenant/metric pair:

```text
new CurrentValue = existing CurrentValue + amount
```

The amount must be greater than zero. The default is one unit, making the method suitable for event counts, while larger positive integer amounts can represent quantities such as bytes or processed records. Negative adjustments and recording zero are rejected with a `TenantIsolationException` whose code is `INVALID_USAGE_AMOUNT`.

The aggregation is a running lifetime total until `ResetUsageAsync` is called. Although records default to a monthly `Period`, the service does not inspect that value or reset counters at calendar boundaries. It also does not aggregate across metric keys, tenants, processes, or historical periods.

`GetUsageAsync` returns the current record for one tenant/metric pair, or `null` if no record exists. `GetAllMetricsAsync` selects all records whose internal key belongs to the tenant and returns them ordered by `MetricKey`. It returns individual counters rather than a grand total.

`ResetUsageAsync` changes an existing record's `CurrentValue` to zero and updates its period and reset timestamps. Resetting an unknown tenant/metric pair is a no-op; it does not create a record. A reset keeps the record and its local `QuotaLimit`.

## Quota checks and enforcement

Quota checks read tenant configuration using the key `quota:<metricKey>`. A configuration value that parses as a `long` is treated as the quota; a missing or nonnumeric value means unlimited. Configuration lookup failures are logged and also treated as unlimited.

The quota boundary is exclusive: usage is within quota only while `CurrentValue < quotaLimit`. Reaching the configured limit is therefore denied, as is exceeding it.

- `IsWithinQuotaAsync` returns a Boolean result.
- `CheckQuotaAsync` returns a `QuotaCheckResult` containing the current usage, configured limit, percentage, and violation details.
- `EnforceQuotaAsync` throws `TenantIsolationException` with code `QUOTA_EXCEEDED` when `CheckQuotaAsync` denies the metric.

Quota enforcement checks current usage only. It does not accept a proposed amount, reserve capacity, or record usage. A caller that wants to check and then count an operation must invoke enforcement and recording separately.

`SetQuotaAsync` sets `TenantUsageRecord.QuotaLimit`, which controls the record's calculated quota properties and the warnings emitted by `RecordUsageAsync`. It does not write the `quota:<metricKey>` tenant configuration used by `IsWithinQuotaAsync`, `CheckQuotaAsync`, and `EnforceQuotaAsync`. Applications that rely on enforcement must store the quota through `ConfigurationService` under the configuration key described above.

## Logging

The service writes an information log whenever usage is recorded, a record is reset, or a local quota is set. Recording also writes a warning when the record's local quota has been reached or when usage is at least 80 percent of that quota. The warning threshold is the default argument of `TenantUsageRecord.IsApproachingLimit()`.

## Registration and lifetime

Register the default implementation with dependency injection:

```csharp
services.AddTenantUsageMetering();
```

`AddTenantUsageMetering` registers `ITenantUsageMeteringService` as a singleton, so records are shared within one dependency-injection container. The data is not persisted and disappears when the process or container restarts. Separate application instances maintain separate totals, making the default implementation unsuitable for authoritative aggregation in a multi-node deployment; use a persistent or distributed implementation of `ITenantUsageMeteringService` for that scenario.

The `UsageMeteringOptions` registered by the extension are not consumed by `TenantUsageMeteringService`. In particular, this implementation always uses the model's default period, uses an 80-percent warning threshold, does not throw while recording an exceeded quota, and does not prune metric keys.

## Example

```csharp
var tenantId = Guid.Parse("eb369d02-41c7-46f2-96af-ee3097c221ab");

await configurationService.SetConfigurationAsync(
    tenantId,
    "quota:api_calls",
    "10000");

await meteringService.EnforceQuotaAsync(tenantId, "api_calls");
TenantUsageRecord usage = await meteringService.RecordUsageAsync(
    tenantId,
    "api_calls",
    amount: 1);

IReadOnlyList<TenantUsageRecord> metrics =
    await meteringService.GetAllMetricsAsync(tenantId);
```

The exact `ConfigurationService` write API should be selected from the application's configuration workflow; the essential enforcement convention is the `quota:api_calls` key and a value parseable as a `long`.
