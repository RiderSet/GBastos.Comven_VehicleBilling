namespace Comven_VehicleBilling.Application.Abstractions.Persistence;

public sealed record InvoiceReconciliationClaim(
    Guid InvoiceId,
    Guid LockId);