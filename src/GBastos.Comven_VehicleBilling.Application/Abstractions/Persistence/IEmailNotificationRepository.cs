using Comven_VehicleBilling.Application.EmailNotifications;

namespace Comven_VehicleBilling.Application.Abstractions.Persistence;

public interface IEmailNotificationRepository
{
    Task<bool> TryAddAsync(
        EmailNotificationDraft notification,
        CancellationToken cancellationToken = default);
}
