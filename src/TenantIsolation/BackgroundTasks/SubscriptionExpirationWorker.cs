#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TenantIsolation.Services;

namespace TenantIsolation.BackgroundTasks;

/// <summary>
/// Background worker for checking tenant subscription expirations
/// Sends notifications and automatically suspends expired subscriptions
/// Runs periodically to ensure timely notifications and enforcement
/// </summary>
public class SubscriptionExpirationWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<SubscriptionExpirationWorker> _logger;
    private readonly PeriodicTimer _timer;

    // Check every 6 hours
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    // Look-ahead window (days) for subscriptions that are about to expire
    private const int ExpiringSoonWindowDays = 30;

    // Look-ahead window (days) used to fetch subscriptions that have already expired
    private const int ExpiredWindowDays = 0;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubscriptionExpirationWorker"/> class.
    /// </summary>
    /// <param name="serviceProvider">The service provider used to create scopes for subscription checks.</param>
    /// <param name="logger">The logger used to record worker activity.</param>
    public SubscriptionExpirationWorker(
        IServiceProvider serviceProvider,
        ILogger<SubscriptionExpirationWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _serviceProvider = serviceProvider;
        _logger = logger;
        _timer = new PeriodicTimer(CheckInterval);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Subscription expiration worker started");

        // Run immediately, then on interval
        await CheckSubscriptionsAsync(stoppingToken);

        try
        {
            while (await _timer.WaitForNextTickAsync(stoppingToken))
            {
                await CheckSubscriptionsAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Subscription expiration worker stopped");
        }
    }

    /// <summary>
    /// Check for expiring subscriptions and take action
    /// </summary>
    private async Task CheckSubscriptionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var tenantService = scope.ServiceProvider.GetRequiredService<TenantService>();

            _logger.LogInformation("Checking for expiring subscriptions");

            // Get subscriptions expiring within the soon-to-expire window
            var expiringTenants = await tenantService.GetExpiringSubscriptionsAsync(ExpiringSoonWindowDays);
            if (expiringTenants.Count == 0)
            {
                _logger.LogDebug("No expiring subscriptions found");
                return;
            }

            _logger.LogInformation("Found {Count} tenants with expiring subscriptions", expiringTenants.Count);

            // Get subscriptions that have already expired
            var expiredTenants = await tenantService.GetExpiringSubscriptionsAsync(ExpiredWindowDays);

            // Handle expired subscriptions
            foreach (var tenant in expiredTenants)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    _logger.LogWarning("Subscription expired for tenant {TenantId}. Suspending...",
                        tenant.Id);

                    // Suspend the tenant due to expired subscription
                    await tenantService.SuspendTenantAsync(tenant.Id, "Subscription expired");

                    _logger.LogInformation("Suspended tenant {TenantId} due to expired subscription",
                        tenant.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error suspending tenant {TenantId} with expired subscription",
                        tenant.Id);
                }
            }

            // Log warning for soon-to-expire subscriptions (for notification purposes)
            var soonToExpire = expiringTenants
                .Where(t => !expiredTenants.Contains(t))
                .ToList();

            if (soonToExpire.Count > 0)
            {
                // Wrap per-tenant notification logic in try/catch to avoid one failure breaking the loop
                foreach (var tenant in soonToExpire)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        _logger.LogWarning("Tenant {TenantId} subscription expires soon", tenant.Id);
                        // Placeholder for notification logic (e.g., email, webhook) could be added here.
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error handling soon-to-expire notification for tenant {TenantId}", tenant.Id);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in subscription expiration check");
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        await base.StopAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _timer?.Dispose();
        base.Dispose();
    }
}

/// <summary>
/// Extension method to register subscription expiration worker
/// </summary>
public static class SubscriptionExpirationWorkerExtensions
{
    /// <summary>
    /// Registers the subscription expiration worker with the host.
    /// </summary>
    /// <param name="builder">The host builder to configure.</param>
    /// <returns>The configured host builder.</returns>
    public static IHostBuilder AddSubscriptionExpirationWorker(this IHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.ConfigureServices((context, services) =>
        {
            services.AddHostedService<SubscriptionExpirationWorker>();
        });
    }
}
