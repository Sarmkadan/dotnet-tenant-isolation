#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TenantIsolation.Services;

/// <summary>
/// Notification types
/// </summary>
public enum NotificationType
{
    /// <summary>
    /// Informational notification
    /// </summary>
    Info,

    /// <summary>
    /// Warning notification
    /// </summary>
    Warning,

    /// <summary>
    /// Error notification
    /// </summary>
    Error,

    /// <summary>
    /// Success notification
    /// </summary>
    Success
}

/// <summary>
/// In-app notification
/// </summary>
public class Notification
{
    /// <summary>
    /// Unique notification identifier (GUID in "N" format)
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Notification title
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Notification body text
    /// </summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Notification type
    /// </summary>
    public NotificationType Type { get; set; } = NotificationType.Info;

    /// <summary>
    /// ID of the user the notification is addressed to, or <c>null</c> for tenant-wide notifications
    /// </summary>
    public string? RecipientUserId { get; set; }

    /// <summary>
    /// ID of the tenant the notification belongs to, if any
    /// </summary>
    public Guid? TenantId { get; set; }

    /// <summary>
    /// UTC timestamp when the notification was created
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// UTC timestamp when the notification was marked as read, or <c>null</c> if unread
    /// </summary>
    public DateTime? ReadAt { get; set; }

    /// <summary>
    /// Arbitrary key/value pairs attached to the notification
    /// </summary>
    public Dictionary<string, string> Metadata { get; set; } = new();

    /// <summary>
    /// UTC timestamp after which the notification is no longer relevant, or <c>null</c> if it never expires
    /// </summary>
    public DateTime? ExpiresAt { get; set; }
}

/// <summary>
/// Notification service interface
/// </summary>
public interface INotificationService
{
    /// <summary>
    /// Send notification to user
    /// </summary>
    Task<Notification> SendNotificationAsync(Notification notification);

    /// <summary>
    /// Send notification to tenant users
    /// </summary>
    Task SendTenantNotificationAsync(Guid tenantId, string title, string message, NotificationType type = NotificationType.Info);

    /// <summary>
    /// Get unread notifications for user
    /// </summary>
    Task<IEnumerable<Notification>> GetUnreadNotificationsAsync(string userId);

    /// <summary>
    /// Mark notification as read
    /// </summary>
    Task<bool> MarkAsReadAsync(string notificationId);

    /// <summary>
    /// Delete notification
    /// </summary>
    Task<bool> DeleteNotificationAsync(string notificationId);

    /// <summary>
    /// Get notification history
    /// </summary>
    Task<IEnumerable<Notification>> GetNotificationHistoryAsync(string userId, int limit = 50);
}

/// <summary>
/// Notification service implementation
/// Stores notifications in memory (should use persistent storage in production)
/// </summary>
public class NotificationService : INotificationService
{
    private readonly ConcurrentDictionary<string, Notification> _notifications;
    private readonly ConcurrentDictionary<string, List<string>> _userNotifications; // userId -> list of notification IDs
    private readonly ILogger<NotificationService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationService"/> class
    /// </summary>
    /// <param name="logger">Logger used to record notification activity</param>
    public NotificationService(ILogger<NotificationService> logger)
    {
        _notifications = new ConcurrentDictionary<string, Notification>();
        _userNotifications = new ConcurrentDictionary<string, List<string>>();
        _logger = logger;
    }

    /// <summary>
    /// Stores the notification and associates it with its recipient user, if one is set
    /// </summary>
    /// <param name="notification">Notification to send</param>
    /// <returns>The stored notification</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="notification"/> is <c>null</c></exception>
    /// <exception cref="InvalidOperationException">Thrown when a notification with the same ID is already stored</exception>
    public async Task<Notification> SendNotificationAsync(Notification notification)
    {
        if (notification == null)
            throw new ArgumentNullException(nameof(notification));

        _logger.LogInformation("Sending notification to user {RecipientUserId}", notification.RecipientUserId);

        if (!_notifications.TryAdd(notification.Id, notification))
        {
            _logger.LogError("Failed to add notification {NotificationId} to store", notification.Id);
            throw new InvalidOperationException("Failed to send notification");
        }

        // Track user notification
        if (!string.IsNullOrEmpty(notification.RecipientUserId))
        {
            _userNotifications.AddOrUpdate(
                notification.RecipientUserId,
                new List<string> { notification.Id },
                (_, list) =>
                {
                    list.Add(notification.Id);
                    return list;
                });
        }

        _logger.LogInformation("Notification {NotificationId} sent successfully to user {RecipientUserId}", notification.Id, notification.RecipientUserId);

        return await Task.FromResult(notification);
    }

    /// <summary>
    /// Creates a notification for a tenant and stores it
    /// </summary>
    /// <param name="tenantId">ID of the tenant to notify</param>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification body text</param>
    /// <param name="type">Notification type</param>
    public async Task SendTenantNotificationAsync(
        Guid tenantId,
        string title,
        string message,
        NotificationType type = NotificationType.Info)
    {
        _logger.LogInformation("Sending tenant notification to {TenantId}", tenantId);

        var notification = new Notification
        {
            Title = title,
            Message = message,
            Type = type,
            TenantId = tenantId
        };

        await SendNotificationAsync(notification);

        _logger.LogInformation("Tenant notification sent to {TenantId}", tenantId);
    }

    /// <summary>
    /// Returns the user's unread notifications, newest first
    /// </summary>
    /// <param name="userId">ID of the user</param>
    /// <returns>Unread notifications, or an empty list if <paramref name="userId"/> is null or empty</returns>
    public async Task<IEnumerable<Notification>> GetUnreadNotificationsAsync(string userId)
    {
        _logger.LogInformation("Getting unread notifications for user {UserId}", userId);

        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("User ID is null or empty when fetching unread notifications");
            return new List<Notification>();
        }

        var unread = _notifications.Values
            .Where(n => n.RecipientUserId == userId && n.ReadAt == null)
            .OrderByDescending(n => n.CreatedAt)
            .ToList();

        _logger.LogInformation("Found {Count} unread notifications for user {UserId}", unread.Count, userId);

        return await Task.FromResult(unread);
    }

    /// <summary>
    /// Sets the read timestamp of a notification to the current UTC time
    /// </summary>
    /// <param name="notificationId">ID of the notification</param>
    /// <returns><c>true</c> if the notification was found; otherwise <c>false</c></returns>
    public async Task<bool> MarkAsReadAsync(string notificationId)
    {
        _logger.LogInformation("Marking notification {NotificationId} as read", notificationId);

        if (!_notifications.TryGetValue(notificationId, out var notification))
        {
            _logger.LogWarning("Notification {NotificationId} not found when attempting to mark as read", notificationId);
            return false;
        }

        notification.ReadAt = DateTime.UtcNow;
        _logger.LogInformation("Notification {NotificationId} marked as read", notificationId);

        return await Task.FromResult(true);
    }

    /// <summary>
    /// Removes a notification from the store and from its recipient's list
    /// </summary>
    /// <param name="notificationId">ID of the notification to delete</param>
    /// <returns><c>true</c> if the notification was deleted; <c>false</c> if it was not found</returns>
    public async Task<bool> DeleteNotificationAsync(string notificationId)
    {
        _logger.LogInformation("Deleting notification {NotificationId}", notificationId);

        if (!_notifications.TryRemove(notificationId, out var notification))
        {
            _logger.LogWarning("Notification {NotificationId} not found when attempting to delete", notificationId);
            return false;
        }

        // Remove from user's notification list
        if (!string.IsNullOrEmpty(notification.RecipientUserId) &&
            _userNotifications.TryGetValue(notification.RecipientUserId, out var userNotifs))
        {
            userNotifs.Remove(notificationId);
        }

        _logger.LogInformation("Notification {NotificationId} deleted successfully", notificationId);
        return await Task.FromResult(true);
    }

    /// <summary>
    /// Returns the user's notifications, read and unread, newest first
    /// </summary>
    /// <param name="userId">ID of the user</param>
    /// <param name="limit">Maximum number of notifications to return</param>
    /// <returns>Up to <paramref name="limit"/> notifications, or an empty list if <paramref name="userId"/> is null or empty</returns>
    public async Task<IEnumerable<Notification>> GetNotificationHistoryAsync(string userId, int limit = 50)
    {
        _logger.LogInformation("Getting notification history for user {UserId} with limit {Limit}", userId, limit);

        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("User ID is null or empty when fetching notification history");
            return new List<Notification>();
        }

        var history = _notifications.Values
            .Where(n => n.RecipientUserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .Take(limit)
            .ToList();

        _logger.LogInformation("Found {Count} notifications in history for user {UserId}", history.Count, userId);

        return await Task.FromResult(history);
    }
}

/// <summary>
/// Extension method to register notification service
/// </summary>
public static class NotificationServiceExtensions
{
    /// <summary>
    /// Registers <see cref="NotificationService"/> as a singleton implementation of <see cref="INotificationService"/>
    /// </summary>
    /// <param name="services">Service collection to add the service to</param>
    /// <returns>The same service collection, for chaining</returns>
    public static IServiceCollection AddNotificationService(this IServiceCollection services)
    {
        services.AddSingleton<INotificationService, NotificationService>();
        return services;
    }
}

/// <summary>
/// Message format strings for notification events
/// </summary>
public static class NotificationTemplates
{
    /// <summary>
    /// Format for a sent notification; placeholders: recipient user ID, notification title
    /// </summary>
    public const string NotificationSent = "Notification sent to user {0}: {1}";

    /// <summary>
    /// Format for a deleted notification; placeholder: notification ID
    /// </summary>
    public const string NotificationDeleted = "Deleted notification {0}";
}
