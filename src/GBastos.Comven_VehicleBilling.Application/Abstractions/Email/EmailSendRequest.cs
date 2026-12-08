namespace Comven_VehicleBilling.Application.Abstractions.Email;

public sealed record EmailSendRequest(
    string Recipient,
    string Subject,
    string Body,
    Guid CorrelationId);
