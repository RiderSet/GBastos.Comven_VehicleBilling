namespace Comven_VehicleBilling.Application.EmailNotifications;

public sealed record EmailNotificationDraft(
    Guid EventId,
    Guid InvoiceId,
    Guid CustomerId,
    PaymentEmailNotificationType NotificationType,
    string RecipientEmail,
    string Subject,
    string Body,
    DateTimeOffset CreatedAt);
