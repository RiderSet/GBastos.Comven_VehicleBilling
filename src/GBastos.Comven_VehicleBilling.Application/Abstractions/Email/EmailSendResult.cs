namespace Comven_VehicleBilling.Application.Abstractions.Email;

public enum EmailSendStatus
{
    Accepted = 1,
    TransientFailure = 2,
    PermanentFailure = 3,
    Unknown = 4
}

public sealed record EmailSendResult(
    EmailSendStatus Status,
    string? ErrorMessage = null);
