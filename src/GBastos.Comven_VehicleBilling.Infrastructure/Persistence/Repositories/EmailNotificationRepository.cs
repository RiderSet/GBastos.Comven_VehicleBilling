using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.EmailNotifications;
using Comven_VehicleBilling.Infrastructure.EmailNotifications;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.Infrastructure.Persistence.Repositories;

public sealed class EmailNotificationRepository
    : IEmailNotificationRepository
{
    private readonly VehicleBillingDbContext _dbContext;

    public EmailNotificationRepository(
        VehicleBillingDbContext dbContext)
    {
        _dbContext = dbContext
            ?? throw new ArgumentNullException(nameof(dbContext));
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
}
