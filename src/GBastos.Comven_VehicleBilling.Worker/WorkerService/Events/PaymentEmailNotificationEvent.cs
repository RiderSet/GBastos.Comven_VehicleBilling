namespace Comven_VehicleBilling.WorkerService.Events;

public sealed record PaymentEmailNotificationEvent(
    Guid EventId,
    Guid InvoiceId,
    Guid CustomerId,
    decimal Amount,
    string Status,
    DateTimeOffset OccurredAt);
