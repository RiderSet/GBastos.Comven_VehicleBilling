using Comven_VehicleBilling.Application.EmailNotifications;

namespace Comven_VehicleBilling.Infrastructure.EmailNotifications;

public sealed class EmailNotification
{
    public Guid Id { get; private set; }

    public Guid EventId { get; private set; }

    public Guid InvoiceId { get; private set; }

    public Guid CustomerId { get; private set; }

    public PaymentEmailNotificationType NotificationType { get; private set; }

    public string RecipientEmail { get; private set; } = string.Empty;

    public string Subject { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public EmailNotificationStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    public int AttemptCount { get; private set; }

    public DateTimeOffset? NextAttemptAt { get; private set; }

    public string? LastError { get; private set; }

    public Guid? LockId { get; private set; }

    public DateTimeOffset? LockedUntil { get; private set; }

    private EmailNotification()
    {
        // Entity Framework Core.
    }

    public EmailNotification(
        Guid eventId,
        Guid invoiceId,
        Guid customerId,
        PaymentEmailNotificationType notificationType,
        string recipientEmail,
        string subject,
        string body,
        DateTimeOffset createdAt)
    {
        if (eventId == Guid.Empty)
            throw new ArgumentException("EventId inválido.", nameof(eventId));

        if (invoiceId == Guid.Empty)
            throw new ArgumentException("InvoiceId inválido.", nameof(invoiceId));

        if (customerId == Guid.Empty)
            throw new ArgumentException("CustomerId inválido.", nameof(customerId));

        if (!Enum.IsDefined(notificationType))
            throw new ArgumentException("Tipo de notificação inválido.", nameof(notificationType));

        ArgumentException.ThrowIfNullOrWhiteSpace(recipientEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        if (recipientEmail.Length > 320)
            throw new ArgumentOutOfRangeException(nameof(recipientEmail));

        if (subject.Length > 500)
            throw new ArgumentOutOfRangeException(nameof(subject));

        Id = Guid.NewGuid();
        EventId = eventId;
        InvoiceId = invoiceId;
        CustomerId = customerId;
        NotificationType = notificationType;
        RecipientEmail = recipientEmail.Trim();
        Subject = subject;
        Body = body;
        Status = EmailNotificationStatus.Pending;
        CreatedAt = createdAt.ToUniversalTime();
        AttemptCount = 0;
    }
}
