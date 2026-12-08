namespace Comven_VehicleBilling.Application.Abstractions.Email;

public interface IEmailSender
{
    Task<EmailSendResult> SendAsync(
        EmailSendRequest request,
        CancellationToken cancellationToken = default);
}
