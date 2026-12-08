namespace Comven_VehicleBilling.Application.EmailNotifications;

public sealed record PaymentEmailNotificationRequest(
    Guid EventId,
    Guid InvoiceId,
    Guid CustomerId,
    decimal Amount,
    PaymentEmailNotificationType NotificationType,
    DateTimeOffset OccurredAt);
