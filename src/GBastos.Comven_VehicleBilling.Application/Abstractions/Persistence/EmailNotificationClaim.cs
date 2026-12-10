namespace Comven_VehicleBilling.Application.Abstractions.Persistence;

public sealed record EmailNotificationClaim(
    Guid NotificationId,
    Guid LockId,
    string RecipientEmail,
    string Subject,
    string Body,
    int AttemptCount);
