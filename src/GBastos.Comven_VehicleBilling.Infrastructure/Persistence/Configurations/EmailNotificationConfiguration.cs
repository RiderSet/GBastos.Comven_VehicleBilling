using Comven_VehicleBilling.Infrastructure.EmailNotifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Comven_VehicleBilling.Infrastructure.Persistence.Configurations;

public sealed class EmailNotificationConfiguration
    : IEntityTypeConfiguration<EmailNotification>
{
    public void Configure(EntityTypeBuilder<EmailNotification> builder)
    {
        builder.ToTable("email_notifications");

        builder.HasKey(notification => notification.Id);

        builder.Property(notification => notification.Id)
            .HasColumnName("id")
            .HasColumnType("uuid")
            .ValueGeneratedNever();

        builder.Property(notification => notification.EventId)
            .HasColumnName("event_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(notification => notification.InvoiceId)
            .HasColumnName("invoice_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(notification => notification.CustomerId)
            .HasColumnName("customer_id")
            .HasColumnType("uuid")
            .IsRequired();

        builder.Property(notification => notification.NotificationType)
            .HasColumnName("notification_type")
            .HasConversion<int>()
            .IsRequired();

        builder.Property(notification => notification.RecipientEmail)
            .HasColumnName("recipient_email")
            .HasMaxLength(320)
            .IsRequired();

        builder.Property(notification => notification.Subject)
            .HasColumnName("subject")
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(notification => notification.Body)
            .HasColumnName("body")
            .HasColumnType("text")
            .IsRequired();

        builder.Property(notification => notification.Status)
            .HasColumnName("status")
            .HasConversion<int>()
            .HasDefaultValue(EmailNotificationStatus.Pending)
            .HasSentinel((EmailNotificationStatus)0)
            .IsRequired();

        builder.Property(notification => notification.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        builder.Property(notification => notification.SentAt)
            .HasColumnName("sent_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired(false);

        builder.Property(notification => notification.AttemptCount)
            .HasColumnName("attempt_count")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(notification => notification.NextAttemptAt)
            .HasColumnName("next_attempt_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired(false);

        builder.Property(notification => notification.LastError)
            .HasColumnName("last_error")
            .HasColumnType("text")
            .IsRequired(false);

        builder.Property(notification => notification.LockId)
            .HasColumnName("lock_id")
            .HasColumnType("uuid")
            .IsRequired(false);

        builder.Property(notification => notification.LockedUntil)
            .HasColumnName("locked_until")
            .HasColumnType("timestamp with time zone")
            .IsRequired(false);

        builder.HasIndex(notification => new
        {
            notification.EventId,
            notification.NotificationType
        })
        .IsUnique()
        .HasDatabaseName("ux_email_notifications_event_type");

        builder.HasIndex(notification => new
        {
            notification.Status,
            notification.NextAttemptAt,
            notification.LockedUntil,
            notification.CreatedAt
        })
        .HasDatabaseName("ix_email_notifications_pending");
    }
}

