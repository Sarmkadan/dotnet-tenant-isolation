#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TenantIsolation.Events;

/// <summary>
/// Event handler delegate
/// </summary>
/// <typeparam name="TEvent">The tenant event type handled by the delegate</typeparam>
/// <param name="event">The event to handle</param>
/// <returns>A task that completes when the handler has finished processing the event</returns>
public delegate Task EventHandlerDelegate<in TEvent>(TEvent @event) where TEvent : TenantEvent;

/// <summary>
/// Configuration options controlling per-handler retry and backoff behavior for <see cref="EventBus"/>
/// </summary>
public sealed class PublisherResilienceOptions
{
    /// <summary>
    /// Maximum number of retry attempts performed for a handler after its initial failed invocation
    /// Defaults to 3
    /// </summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// Base delay used to compute exponential backoff between retry attempts
    /// The delay before attempt N is <c>BaseDelay * 2^(N-1)</c>
    /// Defaults to 200 milliseconds
    /// </summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// Sink that receives events whose handler exhausted all configured retry attempts
/// </summary>
public interface IDeadLetterSink
{
    /// <summary>
    /// Handle an event whose delivery to a specific handler permanently failed
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type that could not be delivered</typeparam>
    /// <param name="event">The event that could not be delivered</param>
    /// <param name="handlerName">Name of the handler that failed to process the event</param>
    /// <param name="exception">The last exception thrown by the handler</param>
    /// <returns>A task that completes when the failed event has been handled</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="event"/>, <paramref name="handlerName"/>, or <paramref name="exception"/> is null</exception>
    Task HandleAsync<TEvent>(TEvent @event, string handlerName, Exception exception) where TEvent : TenantEvent;
}

/// <summary>
/// Default dead-letter sink implementation that logs the failure
/// Suitable as a fallback when no dedicated dead-letter storage is configured
/// </summary>
public sealed class LoggingDeadLetterSink : IDeadLetterSink
{
    private readonly ILogger<LoggingDeadLetterSink> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LoggingDeadLetterSink"/>
    /// </summary>
    /// <param name="logger">Logger used to record dead-lettered events</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is null</exception>
    public LoggingDeadLetterSink(ILogger<LoggingDeadLetterSink> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>
    /// Logs the event, handler name, and terminal exception at error level
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type that could not be delivered</typeparam>
    /// <param name="event">The event that could not be delivered</param>
    /// <param name="handlerName">Name of the handler that failed to process the event</param>
    /// <param name="exception">The last exception thrown by the handler</param>
    /// <returns>A completed task, since logging is synchronous</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="event"/>, <paramref name="handlerName"/>, or <paramref name="exception"/> is null</exception>
    public Task HandleAsync<TEvent>(TEvent @event, string handlerName, Exception exception) where TEvent : TenantEvent
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentException.ThrowIfNullOrEmpty(handlerName);
        ArgumentNullException.ThrowIfNull(exception);

        _logger.LogError(exception,
            "Dead-lettered event {EventType} (ID: {EventId}) for tenant {TenantId} after exhausting retries for handler {HandlerName}",
            typeof(TEvent).Name, @event.EventId, @event.TenantId, handlerName);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Event bus interface for pub-sub communication
/// </summary>
public interface IEventBus
{
    /// <summary>
    /// Subscribe to events of specific type
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to subscribe to</typeparam>
    /// <param name="handler">The handler invoked when an event of type <typeparamref name="TEvent"/> is published</param>
    void Subscribe<TEvent>(Func<TEvent, Task> handler) where TEvent : TenantEvent;

    /// <summary>
    /// Unsubscribe from events
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to unsubscribe from</typeparam>
    /// <param name="handler">The handler to remove; no action is taken if it is not registered</param>
    void Unsubscribe<TEvent>(Func<TEvent, Task> handler) where TEvent : TenantEvent;

    /// <summary>
    /// Publish event to all subscribers
    /// Supports covariant dispatch - events are delivered to handlers registered for base types
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type being published</typeparam>
    /// <param name="event">The event to deliver to subscribers</param>
    /// <returns>A task that completes when all subscribers have been invoked</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="event"/> is null.</exception>
    Task PublishAsync<TEvent>(TEvent @event) where TEvent : TenantEvent;

    /// <summary>
    /// Get count of subscribers for event type
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to count subscribers for</typeparam>
    /// <returns>The number of handlers registered for exactly <typeparamref name="TEvent"/></returns>
    int GetSubscriberCount<TEvent>() where TEvent : TenantEvent;

    /// <summary>
    /// Get registered handlers for event type, optionally filtered by tenant
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to get handlers for</typeparam>
    /// <param name="tenantId">Optional tenant ID to filter by. If null or empty, returns all handlers regardless of tenant.</param>
    /// <returns>Filtered list of handlers</returns>
    IEnumerable<EventHandlerInfo> GetHandlers<TEvent>(Guid? tenantId = null) where TEvent : TenantEvent;

    /// <summary>
    /// Forward an event to the dead-letter sink after handler retries have been exhausted
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to dead-letter</typeparam>
    /// <param name="event">The event that could not be delivered after retries</param>
    /// <param name="handlerName">Name of the handler that failed to process the event</param>
    /// <param name="exception">The last exception thrown by the handler</param>
    /// <returns>A task that completes when the dead-letter sink has handled the event</throws>
    Task DeadLetterAsync<TEvent>(TEvent @event, string handlerName, Exception exception) where TEvent : TenantEvent;

    /// <summary>
    /// Gets the dead-letter sink used for events whose handlers exhausted all retry attempts
    /// </summary>
    IDeadLetterSink DeadLetterSink { get; }
}

/// <summary>
/// In-memory event bus implementation using publish-subscribe pattern
/// Supports type-safe event subscriptions and async handling
/// </summary>
public class EventBus : IEventBus
{
    private readonly Dictionary<Type, List<Delegate>> _subscribers = new();
    private readonly ILogger<EventBus> _logger;
    private readonly object _lockObject = new();
    private readonly PublisherResilienceOptions _resilienceOptions;
    private readonly IDeadLetterSink _deadLetterSink;

    /// <summary>
    /// Initializes a new instance of <see cref="EventBus"/>
    /// </summary>
    /// <param name="logger">Logger used to record subscription and publishing activity</param>
    /// <param name="resilienceOptions">
    /// Optional retry/backoff configuration. When null, default <see cref="PublisherResilienceOptions"/> values are used
    /// </param>
    /// <param name="deadLetterSink">
    /// Optional sink invoked once a handler exhausts its retries. When null, a minimal internal fallback that logs
    /// through <paramref name="logger"/> is used instead, so retry exhaustion is never silently swallowed
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is null</exception>
    public EventBus(
        ILogger<EventBus> logger,
        IOptions<PublisherResilienceOptions>? resilienceOptions = null,
        IDeadLetterSink? deadLetterSink = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _resilienceOptions = resilienceOptions?.Value ?? new PublisherResilienceOptions();
        _deadLetterSink = deadLetterSink ?? new FallbackDeadLetterSink(_logger);
    }

    /// <summary>
    /// Gets the dead-letter sink used for events whose handlers exhausted all retry attempts
    /// </summary>
    public IDeadLetterSink DeadLetterSink => _deadLetterSink;

    /// <summary>
    /// Minimal dead-letter sink used when no <see cref="IDeadLetterSink"/> is supplied to the constructor,
    /// so retry exhaustion is never silently swallowed
    /// </summary>
    private sealed class FallbackDeadLetterSink : IDeadLetterSink
    {
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of <see cref="FallbackDeadLetterSink"/>
        /// </summary>
        /// <param name="logger">Logger used to record dead-lettered events</param>
        public FallbackDeadLetterSink(ILogger logger) => _logger = logger;

        /// <summary>
        /// Logs the event, handler name, and terminal exception at error level
        /// </summary>
        /// <typeparam name="TEvent">The tenant event type that could not be delivered</typeparam>
        /// <param name="event">The event that could not be delivered</param>
        /// <param name="handlerName">Name of the handler that failed to process the event</param>
        /// <param name="exception">The last exception thrown by the handler</param>
        /// <returns>A completed task, since logging is synchronous</returns>
        public Task HandleAsync<TEvent>(TEvent @event, string handlerName, Exception exception) where TEvent : TenantEvent
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentException.ThrowIfNullOrEmpty(handlerName);
            ArgumentNullException.ThrowIfNull(exception);

            _logger.LogError(exception,
                "Dead-lettered event {EventType} (ID: {EventId}) for tenant {TenantId} after exhausting retries for handler {HandlerName}",
                typeof(TEvent).Name, @event.EventId, @event.TenantId, handlerName);

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Subscribe to events of specific type
    /// Multiple handlers can subscribe to same event type
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to subscribe to</typeparam>
    /// <param name="handler">The handler invoked when an event of type <typeparamref name="TEvent"/> is published</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is null</exception>
    public void Subscribe<TEvent>(Func<TEvent, Task> handler) where TEvent : TenantEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_lockObject)
        {
            var eventType = typeof(TEvent);
            if (!_subscribers.ContainsKey(eventType))
                _subscribers[eventType] = new List<Delegate>();

            _subscribers[eventType].Add(handler);
            _logger.LogInformation("Subscribed to {EventType}. Total subscribers: {Count}",
                eventType.Name, _subscribers[eventType].Count);
        }
    }

    /// <summary>
    /// Unsubscribe from events
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to unsubscribe from</typeparam>
    /// <param name="handler">The handler to remove; no action is taken if it is not registered</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is null</exception>
    public void Unsubscribe<TEvent>(Func<TEvent, Task> handler) where TEvent : TenantEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_lockObject)
        {
            var eventType = typeof(TEvent);
            if (_subscribers.TryGetValue(eventType, out var handlers))
            {
                handlers.Remove(handler);
                _logger.LogInformation("Unsubscribed from {EventType}. Remaining subscribers: {Count}",
                    eventType.Name, handlers.Count);
            }
        }
    }

    /// <summary>
    /// Publish event to all subscribers
    /// Executes handlers sequentially, collecting any exceptions
    /// Supports covariant dispatch - events are delivered to handlers registered for base types
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type being published</typeparam>
    /// <param name="event">The event to deliver to subscribers</param>
    /// <returns>A task that completes when all subscribers have been invoked</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="event"/> is null.</exception>
    public async Task PublishAsync<TEvent>(TEvent @event) where TEvent : TenantEvent
    {
        ArgumentNullException.ThrowIfNull(@event);

        var eventType = typeof(TEvent);
        List<Delegate> handlers = new();

        lock (_lockObject)
        {
            // Find all handlers for this exact event type
            if (_subscribers.TryGetValue(eventType, out var exactHandlers) && exactHandlers.Count > 0)
            {
                handlers.AddRange(exactHandlers);
            }

            // Find all handlers for base types (covariant dispatch support)
            // Walk up the inheritance chain to find handlers registered for base TenantEvent types
            var currentType = eventType.BaseType;
            while (currentType != null && currentType != typeof(TenantEvent) && currentType != typeof(object))
            {
                if (_subscribers.TryGetValue(currentType, out var baseHandlers) && baseHandlers.Count > 0)
                {
                    handlers.AddRange(baseHandlers);
                }
                currentType = currentType.BaseType;
            }

            if (handlers.Count == 0)
            {
                _logger.LogDebug("No subscribers for event {EventType}", eventType.Name);
                return;
            }

            // Create a copy to allow concurrent modifications
            handlers = new List<Delegate>(handlers);
        }

        _logger.LogInformation("Publishing {EventType} (ID: {EventId}) to {HandlerCount} subscribers",
            eventType.Name, @event.EventId, handlers.Count);

        // Dispatch to each handler independently so a failing handler (even after
        // exhausting its retries) never prevents delivery to the remaining handlers
        foreach (var handler in handlers)
        {
            // Check if handler matches the expected delegate type for this event
            if (handler is Delegate d &&
                d.Method.GetParameters()[0].ParameterType.IsAssignableFrom(eventType))
            {
                // Create a typed delegate that matches the handler's expected parameter type
                var typedHandler = Delegate.CreateDelegate(
                    typeof(Func<,>).MakeGenericType(d.Method.GetParameters()[0].ParameterType, typeof(Task)),
                    handler.Target,
                    d.Method);

                await (Task)typeof(EventBus)
                    .GetMethod("DispatchWithRetryAsyncGeneric", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .MakeGenericMethod(d.Method.GetParameters()[0].ParameterType)
                    .Invoke(this, new object[] { typedHandler, @event });
            }
        }
    }

    /// <summary>
    /// Generic version of DispatchWithRetryAsync for covariant dispatch support
    /// </summary>
    private async Task DispatchWithRetryAsyncGeneric<THandlerEvent>(Func<THandlerEvent, Task> handler, TenantEvent @event)
        where THandlerEvent : TenantEvent
    {
        if (@event is THandlerEvent typedEvent)
        {
            await DispatchWithRetryAsync(handler, typedEvent);
        }
    }

    /// <summary>
    /// Invokes a single handler for an event, retrying on failure with exponential backoff.
    /// If all attempts fail, the event is forwarded to the configured <see cref="IDeadLetterSink"/>
    /// instead of propagating the exception, keeping handler failures isolated
    /// </summary>
    private async Task DispatchWithRetryAsync<TEvent>(Func<TEvent, Task> handler, TEvent @event)
        where TEvent : TenantEvent
    {
        var handlerName = handler.Method.Name;
        var maxRetries = Math.Max(0, _resilienceOptions.MaxRetries);
        var attempt = 0;

        while (true)
        {
            try
            {
                await handler(@event);
                return;
            }
            catch (Exception ex)
            {
                if (attempt >= maxRetries)
                {
                    _logger.LogError(ex,
                        "Handler {HandlerName} for {EventType} (ID: {EventId}) failed after {AttemptCount} attempt(s); dead-lettering",
                        handlerName, typeof(TEvent).Name, @event.EventId, attempt + 1);

                    await _deadLetterSink.HandleAsync(@event, handlerName, ex);
                    return;
                }

                var delay = TimeSpan.FromMilliseconds(
                    _resilienceOptions.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt));

                _logger.LogWarning(ex,
                    "Handler {HandlerName} for {EventType} (ID: {EventId}) failed on attempt {Attempt}; retrying in {DelayMs}ms",
                    handlerName, typeof(TEvent).Name, @event.EventId, attempt + 1, delay.TotalMilliseconds);

                attempt++;
                await Task.Delay(delay);
            }
        }
    }

    /// <summary>
    /// Get count of subscribers for event type
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to count subscribers for</typeparam>
    /// <returns>The number of handlers registered for exactly <typeparamref name="TEvent"/></returns>
    public int GetSubscriberCount<TEvent>() where TEvent : TenantEvent
    {
        lock (_lockObject)
        {
            var eventType = typeof(TEvent);
            return _subscribers.TryGetValue(eventType, out var handlers) ? handlers.Count : 0;
        }
    }

    /// <summary>
    /// Get registered handlers for event type, optionally filtered by tenant
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to get handlers for</typeparam>
    /// <param name="tenantId">Optional tenant ID to filter by. If null or empty, returns all handlers regardless of tenant.</param>
    /// <returns>Filtered list of handlers</returns>
    public IEnumerable<EventHandlerInfo> GetHandlers<TEvent>(Guid? tenantId = null) where TEvent : TenantEvent
    {
        var eventType = typeof(TEvent);

        lock (_lockObject)
        {
            if (!_subscribers.ContainsKey(eventType))
            {
                _subscribers[eventType] = new List<Delegate>();
            }

            var delegates = _subscribers[eventType];

            if (!tenantId.HasValue)
            {
                // Return all handlers
                return delegates.Select(d => new EventHandlerInfo
                {
                    EventType = eventType.Name,
                    HandlerName = d.Method.Name,
                    TenantId = Guid.Empty,
                    RegisteredAt = DateTime.UtcNow,
                    HandlerSignature = d.Method.IsStatic ? "Static" : "Instance",
                    Handler = d
                });
            }

            // Filter by tenant ID - only include handlers whose target has matching TenantId
            // For non-tenant-scoped handlers (Target is null or not TenantEventHandler), include them
            return delegates
                .Where(d =>
                {
                    if (d.Target is null) return true; // Non-scoped handlers (bare lambdas)
                    // Check if it's a TenantEventHandler
                    if (d.Target is TenantEventHandler<TEvent> tenantHandler)
                    {
                        return tenantHandler.TenantId == tenantId.Value;
                    }
                    // For other types, include them (non-tenant-scoped)
                    return true;
                })
                .Select(d => new EventHandlerInfo
                {
                    EventType = eventType.Name,
                    HandlerName = d.Method.Name,
                    TenantId = d.Target is TenantEventHandler<TEvent> th ? th.TenantId : Guid.Empty,
                    RegisteredAt = DateTime.UtcNow,
                    HandlerSignature = d.Method.IsStatic ? "Static" : "Instance",
                    Handler = d
                });
        }
    }

    /// <summary>
    /// Forward an event to the dead-letter sink after handler retries have been exhausted
    /// </summary>
    /// <typeparam name="TEvent">The tenant event type to dead-letter</param>
    /// <param name="event">The event that could not be delivered after retries</param>
    /// <param name="handlerName">Name of the handler that failed to process the event</param>
    /// <param name="exception">The last exception thrown by the handler</param>
    /// <returns>A task that completes when the dead-letter sink has handled the event</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="event"/>, <paramref name="handlerName"/>, or <paramref name="exception"/> is null</exception>
    public async Task DeadLetterAsync<TEvent>(TEvent @event, string handlerName, Exception exception) where TEvent : TenantEvent
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentException.ThrowIfNullOrEmpty(handlerName);
        ArgumentNullException.ThrowIfNull(exception);

        await _deadLetterSink.HandleAsync(@event, handlerName, exception);
    }

    /// <summary>
    /// Clear all subscriptions (useful for testing)
    /// </summary>
    /// <remarks>Removes handlers for every event type; subsequent publishes deliver to no handlers until new subscriptions are added</remarks>
    public void ClearSubscriptions()
    {
        lock (_lockObject)
        {
            _subscribers.Clear();
            _logger.LogInformation("Cleared all event subscriptions");
        }
    }
}

/// <summary>
/// Extension methods for DI registration
/// </summary>
public static class EventBusExtensions
{
    /// <summary>
    /// Register event bus and event publisher in DI container
    /// Uses the default EventPublisher implementation
    /// </summary>
    /// <param name="services">The service collection to register the event bus services into</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="services"/> is null</exception>
    public static IServiceCollection AddEventBus(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IDeadLetterSink, LoggingDeadLetterSink>();
        services.AddSingleton<IEventBus, EventBus>();
        services.AddScoped<IEventPublisher, EventPublisher>();
        return services;
    }
}
