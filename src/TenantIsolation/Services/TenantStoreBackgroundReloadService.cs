#nullable enable

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;
using System;

namespace TenantIsolation.Services;

/// <summary>
/// A background hosted service to manage the lifecycle of the DynamicTenantStore's
/// periodic reloading mechanism.
/// </summary>
public class TenantStoreBackgroundReloadService : IHostedService, IAsyncDisposable
{
    private readonly IDynamicTenantStore _dynamicTenantStore;
    private readonly ILogger<TenantStoreBackgroundReloadService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TenantStoreBackgroundReloadService"/> class.
    /// </summary>
    /// <param name="dynamicTenantStore">The tenant store whose reloading lifecycle this service manages.</param>
    /// <param name="logger">The logger used to report service lifecycle events.</param>
    public TenantStoreBackgroundReloadService(
        IDynamicTenantStore dynamicTenantStore,
        ILogger<TenantStoreBackgroundReloadService> logger)
    {
        ArgumentNullException.ThrowIfNull(dynamicTenantStore);
        ArgumentNullException.ThrowIfNull(logger);

        _dynamicTenantStore = dynamicTenantStore;
        _logger = logger;
    }

    /// <summary>
    /// Starts periodic reloading of tenant data when the host starts.
    /// If the store is not a <see cref="DynamicTenantStore"/>, a warning is logged and nothing is started.
    /// </summary>
    /// <param name="cancellationToken">A token that is observed by the host during startup. It is not used by this method.</param>
    /// <returns>A completed task.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("TenantStoreBackgroundReloadService starting.");
        if (_dynamicTenantStore is DynamicTenantStore concreteStore)
        {
            concreteStore.StartReloading();
        }
        else
        {
            _logger.LogWarning("IDynamicTenantStore implementation is not DynamicTenantStore. Cannot start reloading directly.");
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops periodic reloading of tenant data when the host stops.
    /// If the store is a <see cref="DynamicTenantStore"/>, its reloading is stopped.
    /// </summary>
    /// <param name="cancellationToken">A token that is observed by the host during shutdown. It is not used by this method.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("TenantStoreBackgroundReloadService stopping.");
        if (_dynamicTenantStore is DynamicTenantStore concreteStore)
        {
            concreteStore.StopReloading();
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Releases the resources held by the underlying <see cref="DynamicTenantStore"/>, if it is one.
    /// </summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_dynamicTenantStore is DynamicTenantStore concreteStore)
        {
            concreteStore.Dispose();
        }
        await ValueTask.CompletedTask;
    }
}
