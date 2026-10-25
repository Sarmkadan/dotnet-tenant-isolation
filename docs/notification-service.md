# NotificationService

`NotificationService` is the in-application notification component of the framework. It stores `Notification` records, lets callers address them to a single user or broadcast them for a tenant, and provides per-user queries for unread and historical notifications. Source: `src/TenantIsolation/Services/NotificationService.cs`.

The implementation is an in-memory reference store. It is intended for development, tests, and demos. Production deployments need a persistent `INotificationService` implementation (see [Limitations](#limitations)).

## Types

| Type | Kind | Purpose |
|------|------|---------|
| `NotificationType` | enum | `Info`, `Warning`, `Error`, `Success`. Semantic category of a message. |
| `Notification` | class | A single notification record. |
| `INotificationService` | interface | Public contract used by application code. |
| `NotificationService` | class | In-memory implementation. Registered as a singleton. |
| `NotificationServiceExtensions` | static class | `AddNotificationService(IServiceCollection)` registration helper. |
| `NotificationTemplates` | static class | Log/message format strings (`NotificationSent`, `NotificationDeleted`). |

### Notification

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Id` | `string` | `Guid.NewGuid().ToString("N")` | Unique key. Must be unique within the service instance. |
| `Title` | `string` | `""` | Short subject line. |
| `Message` | `string` | `""` | Body text. |
| `Type` | `NotificationType` | `Info` | Severity/category. |
| `RecipientUserId` | `string?` | `null` | Target user. Drives all per-user queries. |
| `TenantId` | `Guid?` | `null` | Tenant the notification belongs to. Stored only; see [Tenant scoping](#tenant-scoping). |
| `CreatedAt` | `DateTime` | `DateTime.UtcNow` | Creation time. Used for ordering. |
| `ReadAt` | `DateTime?` | `null` | Set by `MarkAsReadAsync`. `null` means unread. |
| `Metadata` | `Dictionary<string, string>` | empty | Free-form key/value data for callers. Not interpreted by the service. |
| `ExpiresAt` | `DateTime?` | `null` | Stored only. Not checked or enforced by the service. |

## Registration

```csharp
services.AddNotificationService();
```

This registers `INotificationService` as a singleton backed by `NotificationService`. Because the store is held in the instance, the singleton lifetime is required: a transient or scoped registration would give each consumer an empty store.

When the framework is registered through `AddTenantIsolationPhase2Services`, the service is added only if `TenantIsolationOptions.EnableNotifications` is `true`. Its default is `true` (`src/TenantIsolation/Configuration/DependencyInjectionExtensions.cs`).

`NotificationService` takes an `ILogger<NotificationService>` through its constructor. The service has no other dependencies and no configuration options.

## Channels

The service has **one delivery channel: the in-application store**. There is no e-mail, SMS, push, webhook, or SignalR fan-out in this class. The code contains no channel abstraction, and nothing in `NotificationService` pushes a notification to an external system.

A notification becomes visible only when the application reads it back through one of the query methods. The application is responsible for any out-of-band delivery, for example by calling a separate sender after `SendNotificationAsync`.

Logging is the only side effect besides the store. Every operation writes `Information`, `Warning`, or `Error` entries to the logger. Notification bodies are not logged; only IDs, recipient IDs, tenant IDs, and counts are.

## API

### `SendNotificationAsync(Notification notification)`

Stores the notification and returns the same instance.

- Throws `ArgumentNullException` if `notification` is `null`.
- Throws `InvalidOperationException` ("Failed to send notification") if a notification with the same `Id` already exists.
- If `RecipientUserId` is non-empty, the notification ID is appended to an internal per-user index.

### `SendTenantNotificationAsync(Guid tenantId, string title, string message, NotificationType type = Info)`

Creates a notification with `TenantId = tenantId`, `RecipientUserId = null`, and the given title, message, and type, then stores it through `SendNotificationAsync`. It does not enumerate users and does not create one notification per user.

Because `RecipientUserId` is `null`, the notification is not returned by `GetUnreadNotificationsAsync` or `GetNotificationHistoryAsync`. See [Tenant scoping](#tenant-scoping).

### `GetUnreadNotificationsAsync(string userId)`

Returns notifications where `RecipientUserId == userId` and `ReadAt == null`, ordered by `CreatedAt` descending.

- Returns an empty list if `userId` is `null` or empty, and logs a warning.
- Returns an empty list if no match exists.

### `GetNotificationHistoryAsync(string userId, int limit = 50)`

Returns notifications for `userId`, read or unread, ordered by `CreatedAt` descending and capped at `limit`.

- Returns an empty list if `userId` is `null` or empty, and logs a warning.
- `limit` is passed to LINQ `Take`. A value of `0` or below yields an empty result.

### `MarkAsReadAsync(string notificationId)`

Sets `ReadAt` to `DateTime.UtcNow` and returns `true`. Returns `false` if the ID is unknown.

Calling it on a notification that is already read overwrites `ReadAt` with the new time. It does not return `false` in that case.

### `DeleteNotificationAsync(string notificationId)`

Removes the notification from the store and from its recipient's index. Returns `true` if removed, `false` if the ID is unknown.

## Tenant scoping

Tenant scoping is **recorded but not enforced**. The service has no tenant-aware read path.

- `TenantId` is set by `SendTenantNotificationAsync` and can be set by callers of `SendNotificationAsync`. Nothing else reads it.
- None of the query methods (`GetUnreadNotificationsAsync`, `GetNotificationHistoryAsync`) filter by tenant. They filter by `RecipientUserId` only.
- `SendTenantNotificationAsync` creates a notification with no recipient. No query returns notifications without a recipient, so a tenant broadcast is written to the store and cannot be read back through this API.
- `MarkAsReadAsync` and `DeleteNotificationAsync` take only a notification ID. They do not check the caller's user or tenant. Any code that holds an ID can mark or delete that notification.
- The service does not check that a `RecipientUserId` belongs to the tenant named in `TenantId`.

To get tenant-scoped behaviour today, the calling application should:

1. Resolve the tenant first (see [tenant-resolution-middleware](tenant-resolution-middleware.md)).
2. Choose the recipient from that tenant's users.
3. Send a per-user notification with both `RecipientUserId` and `TenantId` set.
4. Verify tenant ownership before calling `MarkAsReadAsync` or `DeleteNotificationAsync` for an ID that came from a request.

## Usage

### Send to one user and read it back

```csharp
var notification = new Notification
{
    Title = "Invoice paid",
    Message = "Invoice #1042 was paid.",
    Type = NotificationType.Success,
    RecipientUserId = user.Id,
    TenantId = tenant.Id,
    Metadata = { ["invoiceId"] = "1042" }
};

await notificationService.SendNotificationAsync(notification);

var unread = await notificationService.GetUnreadNotificationsAsync(user.Id);
await notificationService.MarkAsReadAsync(notification.Id);
```

### Tenant broadcast

```csharp
// Stored with TenantId set and no recipient. Not returned by any query in this service.
await notificationService.SendTenantNotificationAsync(
    tenant.Id,
    "Maintenance window",
    "Service will be read-only on Saturday 02:00-03:00 UTC.",
    NotificationType.Warning);
```

Until the service supports tenant queries, use this method only together with an application-level fan-out that sends one per-user notification for each recipient.

## Limitations

- **Storage is in memory.** Everything is lost on restart. Storage is not shared between instances, so a multi-instance deployment sees different notifications on each node.
- **No tenant filtering on reads.** See [Tenant scoping](#tenant-scoping).
- **Tenant broadcasts are not readable.** Records with `RecipientUserId == null` are stored and never returned.
- **`ExpiresAt` is ignored.** Nothing removes expired notifications. Expired records stay in the store until they are deleted explicitly.
- **No authorization on by-ID operations.** `MarkAsReadAsync` and `DeleteNotificationAsync` accept any ID.
- **Full scans on read.** Query methods enumerate every stored notification. The per-user index (`_userNotifications`) is maintained but not used for lookups, so read cost grows with the total number of notifications.
- **Thread safety is partial.** The store is a `ConcurrentDictionary`, but the per-user index holds plain `List<string>` values. `Add` (in `SendNotificationAsync`) and `Remove` (in `DeleteNotificationAsync`) on the same list are not synchronized and can race. Reads through `GetNotificationHistoryAsync` and `GetUnreadNotificationsAsync` do not touch the index.
- **Read/write races on `Notification`.** `ReadAt` and other properties are mutable plain properties. Concurrent `MarkAsReadAsync` calls can each write a timestamp; the last one wins.

## Related

- [Notification](Notification.md): reference for the `Notification` type.
- [NotificationServiceTests](NotificationServiceTests.md): unit test coverage for this service.
- [ARCHITECTURE](ARCHITECTURE.md): where notifications sit among the framework's services.
- [tenant-resolution-middleware](tenant-resolution-middleware.md): how the current tenant is determined per request.
