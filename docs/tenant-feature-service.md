# TenantFeatureService

Service for managing per-tenant feature flags with rollout percentages, usage tracking, and quota enforcement. Located in `src/TenantIsolation/Services/TenantFeatureService.cs`, namespace `TenantIsolation.Services`.

## Dependencies

| Dependency | Purpose |
|---|---|
| `TenantDbContext` | EF Core database context for persisting feature state |
| `IMemoryCache` | In-memory cache with 30-minute expiry for feature lookups |
| `ILogger<TenantFeatureService>` | Structured logging for enable/disable/bulk operations |

## Public API

### Feature Resolution

#### `IsFeatureEnabledAsync(Guid tenantId, string featureKey) -> Task<bool>`

Checks if a feature is enabled for a tenant. Loads the feature via `GetFeatureAsync`, then calls `TenantFeature.IsAvailable()`. Returns `false` if the feature does not exist.

**Throws:** `ArgumentException` if `featureKey` is null or empty.

#### `GetFeatureAsync(Guid tenantId, string featureKey) -> Task<TenantFeature?>`

Retrieves a single feature by tenant and key. Results are cached under key `feature_{tenantId}_{featureKey}` for 30 minutes. Returns `null` if not found.

**Throws:** `ArgumentException` if `featureKey` is null or empty.

#### `CanUseFeatureAsync(Guid tenantId, string featureKey) -> Task<(bool canUse, string? errorMessage)>`

Comprehensive pre-use check. Loads the feature, returns `(false, "Feature not found")` if missing, otherwise delegates to `TenantFeature.CanUseFeature(out error)`.

### Feature Management

#### `EnableFeatureAsync(Guid tenantId, string featureKey, int? rolloutPercentage = null) -> Task<TenantFeature>`

Enables a feature for a tenant. If the feature does not exist, creates a new `TenantFeature` with `IsEnabled = true` and `RolloutPercentage` defaulting to 100. If it exists, sets `IsEnabled = true` and optionally updates the rollout percentage. Invalidates cache after save.

**Throws:** `ArgumentNullException` if `tenantId` is null. `ArgumentException` if `featureKey` is null or empty.

#### `DisableFeatureAsync(Guid tenantId, string featureKey) -> Task<bool>`

Disables a feature. Sets `IsEnabled = false` and updates timestamp. Returns `false` if the feature does not exist.

**Throws:** `ArgumentNullException` if `tenantId` is null. `ArgumentException` if `featureKey` is null or empty.

#### `SetRolloutPercentageAsync(Guid tenantId, string featureKey, int percentage) -> Task<bool>`

Sets the rollout percentage (0-100) for an existing feature. Returns `false` if not found.

**Throws:** `TenantIsolationException` if `percentage` is outside 0-100. `ArgumentNullException` if `tenantId` is null. `ArgumentException` if `featureKey` is null or empty.

### Feature Listing

#### `GetEnabledFeaturesAsync(Guid tenantId) -> Task<List<TenantFeature>>`

Returns all features where `IsEnabled == true` for the tenant, ordered by `FeatureKey`. Cached under `features_enabled_{tenantId}`.

#### `GetAllFeaturesAsync(Guid tenantId) -> Task<List<TenantFeature>>`

Returns all features for the tenant regardless of state, ordered by `FeatureKey`. Cached under `features_all_{tenantId}`.

#### `GetFeaturesByCategoryAsync(Guid tenantId, string category) -> Task<List<TenantFeature>>`

Returns features filtered by `Category`, ordered by `FeatureKey`. Not cached.

**Throws:** `ArgumentException` if `category` is null or empty.

### Usage Tracking

#### `RecordFeatureUsageAsync(Guid tenantId, string featureKey, long amount = 1) -> Task<bool>`

Records usage for a feature. Checks `TenantFeature.IsUsageLimitExceeded()` first - throws `TenantIsolationException` if the limit is exceeded. Delegates to `TenantFeature.RecordUsage(amount)`. Returns `false` if the feature does not exist.

#### `ResetFeatureUsageAsync(Guid tenantId, string featureKey) -> Task<bool>`

Resets usage counters via `TenantFeature.ResetUsage()`. Returns `false` if the feature does not exist.

**Throws:** `ArgumentNullException` if `tenantId` is null. `ArgumentException` if `featureKey` is null or empty.

#### `CheckUsageLimitAsync(Guid tenantId, string featureKey) -> Task<bool>`

Returns `true` if usage is within limits (i.e., `!IsUsageLimitExceeded()`). Returns `false` if the feature does not exist or if the limit is exceeded.

**Throws:** `ArgumentNullException` if `tenantId` is null. `ArgumentException` if `featureKey` is null or empty.

### Initialization

#### `InitializeDefaultFeaturesAsync(Guid tenantId) -> Task`

Seeds default features from `TenantFeatureFlags`: MultiTenancy, AdvancedSecurity, CustomBranding, DataRetention, ApiAccess. Each is created with `IsEnabled = true` and `RolloutPercentage = 100`. Skips features that already exist. Idempotent.

**Throws:** `ArgumentNullException` if `tenantId` is null.

### Statistics

#### `GetStatisticsAsync(Guid tenantId) -> Task<object>`

Returns an anonymous object with aggregated stats:

| Field | Description |
|---|---|
| `TotalFeatures` | Total feature count |
| `EnabledFeatures` | Count of enabled features |
| `DisabledFeatures` | Count of disabled features |
| `FeaturesWithUsageLimits` | Count with `UsageLimit` set |
| `BetaFeatures` | Count with `AvailabilityLevel == "Beta"` |
| `DeprecatedFeatures` | Count with `DeprecatedAt` set |
| `AverageRollout` | Average rollout percentage among enabled features |

**Throws:** `ArgumentNullException` if `tenantId` is null.

### Bulk Operations

#### `SetBulkRolloutPercentageAsync(IEnumerable<Guid> tenantIds, string featureKey, int percentage, bool enableFeature = true) -> Task<Dictionary<Guid, bool>>`

Sets rollout percentage across multiple tenants. Creates missing features when `enableFeature` is true. Per-tenant errors are caught and logged; the result dictionary maps each tenant to success/failure. Saves once at the end if any tenant succeeded.

**Throws:** `TenantIsolationException` if `percentage` is outside 0-100.

#### `SetBulkFeatureStateAsync(IEnumerable<Guid> tenantIds, string featureKey, bool isEnabled) -> Task<Dictionary<Guid, bool>>`

Enables or disables a feature across multiple tenants. Creates missing features when enabling. Per-tenant errors are caught and logged.

#### `GetBulkFeatureStatusAsync(IEnumerable<Guid> tenantIds, string featureKey) -> Task<Dictionary<Guid, bool>>`

Returns enabled/disabled status for a feature across multiple tenants.

**Throws:** `ArgumentNullException` if `tenantIds` is null. `ArgumentException` if `featureKey` is null or empty.

#### `GetBulkFeaturesAsync(IEnumerable<Guid> tenantIds, string featureKey) -> Task<Dictionary<Guid, TenantFeature?>>`

Returns full feature objects for a feature across multiple tenants.

## Caching Strategy

All cache entries expire after 30 minutes. Three cache key patterns are used:

- `feature_{tenantId}_{featureKey}` - single feature lookup
- `features_enabled_{tenantId}` - enabled features list
- `features_all_{tenantId}` - all features list

Write operations (`Enable`, `Disable`, `SetRollout`, `RecordUsage`, `ResetUsage`, `InitializeDefaults`) invalidate all relevant cache entries for the affected tenant. Bulk operations invalidate per-feature and per-tenant list caches for all affected tenants.
