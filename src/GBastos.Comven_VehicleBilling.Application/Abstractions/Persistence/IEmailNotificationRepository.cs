using Comven_VehicleBilling.Application.EmailNotifications;

namespace Comven_VehicleBilling.Application.Abstractions.Persistence;

public interface IEmailNotificationRepository
{
    Task<bool> TryAddAsync(
        EmailNotificationDraft notification,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmailNotificationClaim>> ClaimPendingAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);

    Task<bool> MarkSentAsync(
        Guid notificationId,
        Guid lockId,
        CancellationToken cancellationToken = default);

    Task<bool> ScheduleRetryAsync(
        Guid notificationId,
        Guid lockId,
        DateTimeOffset nextAttemptAt,
        string error,
        CancellationToken cancellationToken = default);

    Task<bool> MarkFailedAsync(
        Guid notificationId,
        Guid lockId,
        string error,
        CancellationToken cancellationToken = default);

    Task<bool> MarkUnknownAsync(
        Guid notificationId,
        Guid lockId,
        string error,
        CancellationToken cancellationToken = default);

    Task<int> MarkExpiredProcessingAsUnknownAsync(
        CancellationToken cancellationToken = default);
}
