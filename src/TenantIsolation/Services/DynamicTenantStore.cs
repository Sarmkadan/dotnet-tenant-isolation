#nullable enable

using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TenantIsolation.Constants;
using TenantIsolation.Data;
using TenantIsolation.Models;
using Microsoft.Extensions.Options;
using TenantIsolation.Configuration;

namespace TenantIsolation.Services;

/// <summary>
/// A SQL-backed implementation of IDynamicTenantStore that provides and caches
/// tenant information and supports polling for updates.
/// </summary>
public class DynamicTenantStore : IDynamicTenantStore, IDisposable
{
    private readonly TenantRepository _tenantRepository;
    private readonly ILogger<DynamicTenantStore> _logger;
    private volatile ConcurrentDictionary<Guid, Tenant> _tenantCache = new();
    private Timer? _reloadTimer;
    private readonly TenantIsolationOptions _options;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    /// <summary>
    /// Raised when a tenant is added to the store or its data changes.
    /// </summary>
    public event EventHandler<TenantEventArgs>? OnTenantRegistered;

    /// <summary>
    /// Raised when a tenant is removed from the store.
    /// </summary>
    public event EventHandler<TenantEventArgs>? OnTenantRemoved;

    /// <summary>
    /// Initializes a new instance of the <see cref="DynamicTenantStore"/> class and performs an initial synchronous load of active tenants.
    /// </summary>
    /// <param name="tenantRepository">The repository used to read tenant data from the database.</param>
    /// <param name="logger">The logger used to report store activity and errors.</param>
    /// <param name="options">The tenant isolation options, including the reload interval.</param>
    /// <exception cref="ArgumentNullException">Thrown when any of the parameters is <c>null</c>.</exception>
    public DynamicTenantStore(
        TenantRepository tenantRepository,
        ILogger<DynamicTenantStore> logger,
        IOptions<TenantIsolationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(tenantRepository);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);

        _tenantRepository = tenantRepository;
        _logger = logger;
        _options = options.Value;

        // Initial load of tenants
        LoadTenantsAsync().Wait();
    }

    /// <summary>
    /// Starts the background timer for periodically reloading tenant data.
    /// </summary>
    public void StartReloading()
    {
        if (_options.DynamicTenantStoreReloadIntervalMinutes <= 0)
        {
            _logger.LogInformation("DynamicTenantStore reloading is disabled as interval is set to 0 or less.");
            return;
        }

        var interval = TimeSpan.FromMinutes(_options.DynamicTenantStoreReloadIntervalMinutes);
        _reloadTimer = new Timer(_ => _ = ReloadTenantsOnTimerAsync(), null, TimeSpan.Zero, interval);
        _logger.LogInformation("DynamicTenantStore started with a reload interval of {Interval}", interval);
    }

    /// <summary>
    /// Stops the background timer for periodically reloading tenant data.
    /// </summary>
    public void StopReloading()
    {
        _reloadTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _logger.LogInformation("DynamicTenantStore stopped.");
    }

    /// <summary>
    /// Retrieves all active tenants currently held in the cache.
    /// </summary>
    /// <returns>A collection of active tenants.</returns>
    public Task<IEnumerable<Tenant>> GetAllActiveTenantsAsync()
    {
        return Task.FromResult<IEnumerable<Tenant>>(_tenantCache.Values.Where(t => t.Status == TenantStatus.Active));
    }

    /// <summary>
    /// Retrieves a tenant from the cache by its identifier.
    /// </summary>
    /// <param name="tenantId">The unique identifier of the tenant.</param>
    /// <returns>The tenant if found in the cache, otherwise <c>null</c>.</returns>
    public Task<Tenant?> GetTenantByIdAsync(Guid tenantId)
    {
        _tenantCache.TryGetValue(tenantId, out var tenant);
        return Task.FromResult(tenant);
    }

    /// <summary>
    /// Re-reads a single tenant from the database and reconciles the cache with it,
    /// without waiting for the next periodic reload.
    /// </summary>
    public async Task InvalidateTenantAsync(Guid tenantId)
    {
        var latest = await _tenantRepository.GetByIdAsync(tenantId);

        if (latest is { Status: TenantStatus.Active, IsDeleted: false })
        {
            _tenantCache[tenantId] = latest;
            _logger.LogInformation("Tenant {TenantId} ('{TenantSlug}') refreshed in dynamic store.", latest.Id, latest.Slug);
            OnTenantRegistered?.Invoke(this, new TenantEventArgs { Tenant = latest });
        }
        else if (_tenantCache.TryRemove(tenantId, out var removed))
        {
            _logger.LogInformation("Tenant {TenantId} ('{TenantSlug}') removed from dynamic store.", removed.Id, removed.Slug);
            OnTenantRemoved?.Invoke(this, new TenantEventArgs { Tenant = removed });
        }
    }

    /// <summary>
    /// Loads all active tenants from the database into the cache.
    /// </summary>
    private async Task LoadTenantsAsync()
    {
        try
        {
            _logger.LogDebug("Loading tenants from database...");
            var tenants = await _tenantRepository.GetActiveTenantAsync();
            var newCache = new ConcurrentDictionary<Guid, Tenant>(tenants.ToDictionary(t => t.Id));
        // Atomically swap the cache reference using Interlocked.Exchange
        Interlocked.Exchange(ref _tenantCache, newCache);
            _logger.LogInformation("Successfully loaded {Count} tenants.", tenants.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load tenants from database.");
        }
    }

    /// <summary>
    /// Reloads tenants from the database, compares with current cache, and raises events for changes.
    /// Ensures only one reload operation is active at a time.
    /// </summary>
    private async Task ReloadTenantsAsync()
    {
        // Use a semaphore to prevent multiple concurrent reloads if the timer fires quickly
        // or if a previous reload takes longer than the interval. Unlike Monitor, a
        // SemaphoreSlim is not thread-affine, so it can be released after an await.
        if (!_reloadLock.Wait(0))
        {
            _logger.LogDebug("Skipping DynamicTenantStore reload as another reload is already in progress.");
            return;
        }

        try
        {
            _logger.LogDebug("Reloading tenants from database for dynamic store...");
            var latestTenants = await _tenantRepository.GetActiveTenantAsync();
            var latestTenantMap = latestTenants.ToDictionary(t => t.Id);

            var oldTenantIds = _tenantCache.Keys.ToHashSet();
            var newTenantIds = latestTenantMap.Keys.ToHashSet();

            // Build new tenant map completely before any modifications to avoid exposing readers to inconsistent state
        var newCache = new ConcurrentDictionary<Guid, Tenant>(latestTenantMap);

        // Atomically swap the cache reference using Interlocked.Exchange for proper memory barriers
        var oldCache = Interlocked.Exchange(ref _tenantCache, newCache);

        // Determine which tenants were actually removed or added/updated for event notifications
            var removedTenants = new List<Tenant>();
            var addedOrUpdatedTenants = new List<Tenant>();

            // Find removed tenants
            foreach (var removedTenantId in oldTenantIds.Except(newTenantIds))
            {
                if (oldCache.TryGetValue(removedTenantId, out var removedTenant))
                {
                    removedTenants.Add(removedTenant);
                }
            }

            // Find new or updated tenants
            foreach (var latestTenant in latestTenants)
            {
                if (!oldCache.TryGetValue(latestTenant.Id, out var existingTenant) || !TenantsEqual(existingTenant, latestTenant))
                {
                    addedOrUpdatedTenants.Add(latestTenant);
                }
            }

    

            // Raise events after the swap is complete
            foreach (var removedTenant in removedTenants)
            {
                _logger.LogInformation("Tenant {TenantId} ('{TenantSlug}') removed from dynamic store.", removedTenant.Id, removedTenant.Slug);
                OnTenantRemoved?.Invoke(this, new TenantEventArgs { Tenant = removedTenant });
            }

            foreach (var addedTenant in addedOrUpdatedTenants)
            {
                _logger.LogInformation("Tenant {TenantId} ('{TenantSlug}') added or updated in dynamic store.", addedTenant.Id, addedTenant.Slug);
                OnTenantRegistered?.Invoke(this, new TenantEventArgs { Tenant = addedTenant });
            }

            _logger.LogDebug("DynamicTenantStore reload completed. Current active tenants: {Count}", _tenantCache.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reloading tenants for dynamic store.");
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    /// <summary>
    /// Runs a periodic reload from the timer callback and logs any exception, so that
    /// a failure is observed rather than left as an unobserved task fault.
    /// </summary>
    private async Task ReloadTenantsOnTimerAsync()
    {
        try
        {
            await ReloadTenantsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error in DynamicTenantStore reload timer.");
        }
    }

    /// <summary>
    /// Compares two tenant objects to check if they are effectively equal for caching purposes.
    /// </summary>
    private bool TenantsEqual(Tenant t1, Tenant t2)
    {
        // Simple comparison for essential properties.
        // Can be expanded to include more properties if their changes should trigger an update event.
        return t1.Id == t2.Id &&
               t1.Name == t2.Name &&
               t1.Slug == t2.Slug &&
               t1.Status == t2.Status &&
               t1.UpdatedAt == t2.UpdatedAt; // Check UpdateAt to detect changes
    }

    /// <summary>
    /// Releases the resources used by the background reload timer.
    /// </summary>
    public void Dispose()
    {
        _reloadTimer?.Dispose();
    }
}
