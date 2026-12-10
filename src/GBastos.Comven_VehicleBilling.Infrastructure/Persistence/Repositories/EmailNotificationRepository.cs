using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.EmailNotifications;
using Comven_VehicleBilling.Infrastructure.EmailNotifications;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.Infrastructure.Persistence.Repositories;

public sealed class EmailNotificationRepository : IEmailNotificationRepository
{
    private readonly VehicleBillingDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public EmailNotificationRepository(
        VehicleBillingDbContext dbContext,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext
            ?? throw new ArgumentNullException(nameof(dbContext));

        _timeProvider = timeProvider
            ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<bool> TryAddAsync(
        EmailNotificationDraft notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var affectedRows = await _dbContext.Database
            .ExecuteSqlInterpolatedAsync(
                $@"
                    INSERT INTO email_notifications
                    (
                        id,
                        event_id,
                        invoice_id,
                        customer_id,
                        notification_type,
                        recipient_email,
                        subject,
                        body,
                        status,
                        created_at,
                        attempt_count
                    )
                    VALUES
                    (
                        {Guid.NewGuid()},
                        {notification.EventId},
                        {notification.InvoiceId},
                        {notification.CustomerId},
                        {(int)notification.NotificationType},
                        {notification.RecipientEmail},
                        {notification.Subject},
                        {notification.Body},
                        {(int)EmailNotificationStatus.Pending},
                        {notification.CreatedAt.ToUniversalTime()},
                        {0}
                    )
                    ON CONFLICT (event_id, notification_type)
                    DO NOTHING;",
                cancellationToken);

        return affectedRows == 1;
    }

    public async Task<IReadOnlyList<EmailNotificationClaim>> ClaimPendingAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        if (leaseDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));

        var now = _timeProvider.GetUtcNow();
        var lockedUntil = now.Add(leaseDuration);

        var claims = await _dbContext.Database
            .SqlQuery<EmailNotificationClaim>($@"
                WITH candidates AS
                (
                    SELECT id
                    FROM email_notifications
                    WHERE status = {(int)EmailNotificationStatus.Pending}
                      AND (
                          next_attempt_at IS NULL
                          OR next_attempt_at <= {now}
                      )
                    ORDER BY created_at, id
                    LIMIT {batchSize}
                    FOR UPDATE SKIP LOCKED
                ),
                claimed AS
                (
                    UPDATE email_notifications AS notification
                    SET
                        status = {(int)EmailNotificationStatus.Processing},
                        lock_id = gen_random_uuid(),
                        locked_until = {lockedUntil},
                        attempt_count = notification.attempt_count + 1,
                        next_attempt_at = NULL
                    FROM candidates
                    WHERE notification.id = candidates.id
                    RETURNING
                        notification.id,
                        notification.lock_id,
                        notification.recipient_email,
                        notification.subject,
                        notification.body,
                        notification.attempt_count
                )
                SELECT
                    id AS ""NotificationId"",
                    lock_id AS ""LockId"",
                    recipient_email AS ""RecipientEmail"",
                    subject AS ""Subject"",
                    body AS ""Body"",
                    attempt_count AS ""AttemptCount""
                FROM claimed")
            .ToListAsync(cancellationToken);

        return claims;
    }

    public async Task<bool> MarkSentAsync(
        Guid notificationId,
        Guid lockId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();

        var affectedRows = await _dbContext.Database
            .ExecuteSqlInterpolatedAsync(
                $@"
                    UPDATE email_notifications
                    SET
                        status = {(int)EmailNotificationStatus.Sent},
                        sent_at = {now},
                        last_error = NULL,
                        next_attempt_at = NULL,
                        lock_id = NULL,
                        locked_until = NULL
                    WHERE id = {notificationId}
                      AND status = {(int)EmailNotificationStatus.Processing}
                      AND lock_id = {lockId}
                      AND locked_until > {now};",
                cancellationToken);

        return affectedRows == 1;
    }

    public async Task<bool> ScheduleRetryAsync(
        Guid notificationId,
        Guid lockId,
        DateTimeOffset nextAttemptAt,
        string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);

        var now = _timeProvider.GetUtcNow();

        var affectedRows = await _dbContext.Database
            .ExecuteSqlInterpolatedAsync(
                $@"
                    UPDATE email_notifications
                    SET
                        status = {(int)EmailNotificationStatus.Pending},
                        next_attempt_at = {nextAttemptAt.ToUniversalTime()},
                        last_error = {error},
                        lock_id = NULL,
                        locked_until = NULL
                    WHERE id = {notificationId}
                      AND status = {(int)EmailNotificationStatus.Processing}
                      AND lock_id = {lockId}
                      AND locked_until > {now};",
                cancellationToken);

        return affectedRows == 1;
    }

    public async Task<bool> MarkFailedAsync(
        Guid notificationId,
        Guid lockId,
        string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);

        var now = _timeProvider.GetUtcNow();

        var affectedRows = await _dbContext.Database
            .ExecuteSqlInterpolatedAsync(
                $@"
                    UPDATE email_notifications
                    SET
                        status = {(int)EmailNotificationStatus.Failed},
                        last_error = {error},
                        next_attempt_at = NULL,
                        lock_id = NULL,
                        locked_until = NULL
                    WHERE id = {notificationId}
                      AND status = {(int)EmailNotificationStatus.Processing}
                      AND lock_id = {lockId}
                      AND locked_until > {now};",
                cancellationToken);

        return affectedRows == 1;
    }

    public async Task<bool> MarkUnknownAsync(
        Guid notificationId,
        Guid lockId,
        string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);

        var now = _timeProvider.GetUtcNow();

        var affectedRows = await _dbContext.Database
            .ExecuteSqlInterpolatedAsync(
                $@"
                    UPDATE email_notifications
                    SET
                        status = {(int)EmailNotificationStatus.Unknown},
                        last_error = {error},
                        next_attempt_at = NULL,
                        lock_id = NULL,
                        locked_until = NULL
                    WHERE id = {notificationId}
                      AND status = {(int)EmailNotificationStatus.Processing}
                      AND lock_id = {lockId}
                      AND locked_until > {now};",
                cancellationToken);

        return affectedRows == 1;
    }

    public async Task<int> MarkExpiredProcessingAsUnknownAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();

        return await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $@"
                UPDATE email_notifications
                SET
                    status = {(int)EmailNotificationStatus.Unknown},
                    last_error = COALESCE(
                        last_error,
                        'Lease expirado. Resultado SMTP desconhecido; envio automático não repetido.'
                    ),
                    next_attempt_at = NULL,
                    lock_id = NULL,
                    locked_until = NULL
                WHERE status = {(int)EmailNotificationStatus.Processing}
                  AND locked_until IS NOT NULL
                  AND locked_until <= {now};",
            cancellationToken);
    }
}
