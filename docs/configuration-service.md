# ConfigurationService

`ConfigurationService` (`src/TenantIsolation/Services/ConfigurationService.cs`) stores and reads per-tenant key/value settings. Each setting is a `TenantConfiguration` row keyed by `(TenantId, Key)`. Reads go through an `IMemoryCache` with a fixed one-hour absolute expiry. Writes update the database and invalidate the in-process cache entries for that tenant and key.

This page describes how configuration is loaded and resolved. For the full list of methods and their signatures, see the XML docs on the class. The helper methods in `ConfigurationServiceExtensions` are covered in [ConfigurationServiceExtensions.md](ConfigurationServiceExtensions.md).

## Registration and dependencies

- Registered as scoped in `Configuration/DependencyInjectionExtensions.cs` (`services.AddScoped<ConfigurationService>()`).
- Constructor dependencies:
  - `TenantDbContext`: the source of truth for rows.
  - `IMemoryCache`: the host must register one (for example with `AddMemoryCache()`).
  - `ILogger<ConfigurationService>`: logs successful writes and deletes, and conversion failures.
- The tenant is never read from `HttpContext`. Every method takes `Guid tenantId` explicitly. Tenant resolution (header → claims → route → subdomain, see `ARCHITECTURE.md`) happens upstream, and the caller passes the resolved id in.

### Tenant query filter

When `TenantDbContext` is created with a tenant id, `OnModelCreating` adds a query filter on `TenantConfiguration` (`Data/TenantDbContext.cs`, around line 207):

```csharp
modelBuilder.Entity<TenantConfiguration>().HasQueryFilter(tc => tc.TenantId == tenantIdValue);
```

Every lookup in this service runs through the same context, so the filter applies to reads and to the existence check inside `SetConfigurationAsync`. If the `tenantId` argument differs from the context's tenant, the service finds no rows. Writes still use the `tenantId` argument.

## Data model

| Member | Notes |
|---|---|
| `TenantId` | Required. Part of the unique index `(TenantId, Key)` in `TenantDbContext`. |
| `Key` | Required, max 255 chars. Convention is colon-separated segments, e.g. `features:api:enabled`. |
| `Value` | Required. Always stored as a string. |
| `ValueType` | Max 50 chars, default `"string"`. Selects how `Value` is parsed (see below). |
| `IsEncrypted` | Flag only. See [Encryption](#encryption). |
| `IsRequired` | Used by `ValidateRequiredConfigurationsAsync` and by `IsValid`. This service never sets it. |
| `IsOverridable` | Default `true`. This service never sets it. |
| `CreatedAt` / `ModifiedAt` | UTC timestamps. `ModifiedAt` is updated on every update made through `SetConfigurationAsync`. |

## Loading and resolving values

### Single entry: `GetConfigurationAsync(tenantId, key)`

1. Reject a null, empty, or whitespace `key` with `TenantConfigurationException`.
2. Look up the cache entry `config_{tenantId}_{key}`. On a hit, return it.
3. Otherwise query `TenantConfigurations` for `TenantId` and `Key`.
4. If a row is found, cache it for one hour. If not, return `null` **without caching**, so a missing key hits the database on every call.

The method returns the `TenantConfiguration` entity itself, not just `Value`.

### Typed value: `GetConfigurationAsync<T>(tenantId, key)`

Calls the untyped method, then `TenantConfiguration.GetValueAs<T>()`:

| `ValueType` (case-insensitive) | Parsing |
|---|---|
| `bool` | `bool.Parse(Value)` |
| `int`, `int32` | `int.Parse` with invariant culture |
| `long`, `int64` | `long.Parse` with invariant culture |
| `decimal` | `decimal.Parse` with invariant culture |
| `double` | `double.Parse` with invariant culture |
| `json` | `JsonSerializer.Deserialize<T>(Value)` |
| anything else | `(T)(object)Value`, a cast of the raw string |

- Missing key: returns `default`.
- Conversion failure: logs an error and throws `TenantConfigurationException(key, "Failed to convert value to {T}")`.

### Typed value with fallback: `GetConfigurationAsync<T>(tenantId, key, defaultValue)`

- Missing key: returns `defaultValue`.
- Conversion failure: returns `defaultValue` silently. No log entry and no exception.
- A parsed `null` (for example a `json` value of `null`) also falls back to `defaultValue`.

Use this overload only when a bad stored value should not surface as an error. Use the throwing overload when it should.

### All entries: `GetAllConfigurationsAsync(tenantId)`

- Returns `Dictionary<string, string>` of key → raw `Value`. No type conversion is applied.
- Cached under `config_all_{tenantId}` for one hour. Every result is cached, including an empty dictionary.
- `GetConfigurationKeysAsync(tenantId, pattern)` uses this cache. The only wildcard is `*`. `?` is a literal character.

### Existence check: `HasConfigurationAsync(tenantId, key)`

Runs `AnyAsync` against the database and **does not use the cache**.

## Writing values

### `SetConfigurationAsync(tenantId, key, value, valueType = "string", isEncrypted = false)`

Steps, in order:

1. Reject a null, empty, or whitespace key (`TenantConfigurationException`). Reject null `value` or `valueType` (`ArgumentNullException`).
2. Find the existing row for `(tenantId, key)`.
3. If there is none, create a new row with a new `Id`. Otherwise update `Value`, `ValueType`, and `IsEncrypted`, set `ModifiedAt` to now, and mark the row updated.
4. Call `IsValid`. On failure, throw `TenantConfigurationException(key, error)`.
5. `SaveChangesAsync`.
6. Invalidate `config_{tenantId}_{key}` and `config_all_{tenantId}`.
7. Log at Information and return the entity.

Notes:

- Only `Value`, `ValueType`, and `IsEncrypted` are written on update. `Description`, `IsRequired`, and `IsOverridable` are left as they are. A new row gets the entity defaults.
- `IsValid` runs before `SaveChangesAsync`, but after the entity is attached to the context. If it fails, nothing is saved. The pending change stays tracked by that `DbContext` until the context is disposed or saved again.
- `IsValid` rules: the key must not be blank; `Value` must not be blank when `IsRequired` is set; an encrypted value must be at least 16 characters.
- `valueType` is not checked against `value`. A row with `valueType = "int"` and `value = "abc"` is saved, and the error appears only when someone reads it as an int.

### `DeleteConfigurationAsync(tenantId, key)`

Returns `false` if no row exists. Otherwise removes the row, saves, invalidates both cache entries, logs, and returns `true`.

### `SetConfigurationBatchAsync(tenantId, configurations)`

Calls `SetConfigurationAsync` for each entry and returns the count. Each call saves separately, so the batch is **not atomic**. If one entry fails, the entries before it stay saved.

### `ImportConfigurationAsync(tenantId, jsonConfig)`

- Deserializes `jsonConfig` as `Dictionary<string, string>`. Each entry is stored with `valueType = "string"` and `isEncrypted = false`.
- Malformed JSON, or a JSON `null`, throws `TenantConfigurationException("Import", ...)`.
- Like the batch method, it is **not atomic**. It also creates rows as plain strings, so typed reads on imported values depend on the type being `string`.

### `ExportConfigurationAsync(tenantId)`

Returns `GetAllConfigurationsAsync` serialized as a JSON object. The raw `Value` of every row is included, **including rows where `IsEncrypted` is true**. See [Encryption](#encryption) before exporting or logging this output.

## Cache

| Entry | Written by | Invalidated by |
|---|---|---|
| `config_{tenantId}_{key}` | `GetConfigurationAsync` (non-null results only) | `SetConfigurationAsync`, `DeleteConfigurationAsync` for that key |
| `config_all_{tenantId}` | `GetAllConfigurationsAsync` | `SetConfigurationAsync` and `DeleteConfigurationAsync` (for any key) |

- Store: the `IMemoryCache` supplied by the host. The cache is not partitioned by tenant beyond the key prefix.
- TTL: `_cacheExpiry = TimeSpan.FromHours(1)`, an absolute expiry set with `IMemoryCache.Set`. It is hard-coded.
- `TenantIsolationOptions.ConfigurationCacheDurationMinutes` (default `60`, in `Configuration/DependencyInjectionExtensions.cs`) is **not read** by `ConfigurationService`. Changing it has no effect. `ARCHITECTURE.md` mentions this option, but the code does not use it.
- Invalidation is local to the process. In a multi-instance deployment, another instance can serve stale values until its entry expires, up to one hour.
- Cached values are the same `TenantConfiguration` instances returned to callers. Do not mutate them. A change to a cached entity changes the cache, and it may also change the tracked entity in the `DbContext` that loaded it.

## Encryption

`IsEncrypted` only marks a row. `ConfigurationService` does not encrypt or decrypt `Value`. The `IsValid` check only enforces a minimum length of 16 characters on encrypted rows. Encryption, if needed, must happen in the caller before `SetConfigurationAsync` (for example with `Utilities/CryptographyUtility.EncryptAes256`), and decryption must happen after reading.

Because nothing here encrypts the stored data, `ExportConfigurationAsync` and `GetAllConfigurationsAsync` return whatever is in `Value`. Treat their output as sensitive.

## Error summary

| Situation | Result |
|---|---|
| Null, empty, or whitespace key | `TenantConfigurationException` |
| Null `value` or `valueType` in `SetConfigurationAsync` | `ArgumentNullException` |
| `IsValid` fails in `SetConfigurationAsync` | `TenantConfigurationException(key, error)` |
| Missing key, typed read | `default` (or `defaultValue` with the fallback overload) |
| Conversion failure, typed read | `TenantConfigurationException` (logged) |
| Conversion failure, typed read with fallback | `defaultValue` (not logged) |
| Malformed JSON in `ImportConfigurationAsync` | `TenantConfigurationException("Import", ...)` |

## Example

```csharp
// Write
await configService.SetConfigurationAsync(tenantId, "features:api:enabled", "true", "bool");
await configService.SetConfigurationAsync(tenantId, "limits:requestsPerMinute", "120", "int");

// Read with a type and a fallback
bool apiEnabled = await configService.GetConfigurationAsync<bool>(tenantId, "features:api:enabled", false);

// Read with a type and no fallback (throws on conversion failure)
int rpm = await configService.GetConfigurationAsync<int>(tenantId, "limits:requestsPerMinute");

// Discover keys under a prefix
List<string> featureKeys = await configService.GetConfigurationKeysAsync(tenantId, "features:*");
```
