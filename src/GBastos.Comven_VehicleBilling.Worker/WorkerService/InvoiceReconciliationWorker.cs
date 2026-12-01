using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.Invoices;

namespace Comven_VehicleBilling.WorkerService;

public sealed class InvoiceReconciliationWorker : BackgroundService
{
    private const int BatchSize = 10;

    private static readonly TimeSpan ProcessingTimeout =
        TimeSpan.FromMinutes(2);

    private static readonly TimeSpan LeaseDuration =
        TimeSpan.FromMinutes(1);

    private static readonly TimeSpan PollingInterval =
        TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InvoiceReconciliationWorker> _logger;

    public InvoiceReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<InvoiceReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Payment reconciliation worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Payment reconciliation worker cycle failed.");
            }

            try
            {
                await Task.Delay(PollingInterval, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation(
            "Payment reconciliation worker stopped.");
    }

    private async Task ProcessBatchAsync(
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        var repository = scope.ServiceProvider
            .GetRequiredService<IInvoiceRepository>();

        var paymentService = scope.ServiceProvider
            .GetRequiredService<InvoicePaymentService>();

        var claims = await repository.ClaimInvoicesForReconciliationAsync(
            BatchSize,
            ProcessingTimeout,
            LeaseDuration,
            cancellationToken);

        if (claims.Count == 0)
            return;

        _logger.LogInformation(
            "{Count} invoice(s) claimed for reconciliation.",
            claims.Count);

        foreach (var claim in claims)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var result = await paymentService.ReconcileClaimedAsync(
                    claim.InvoiceId,
                    claim.LockId,
                    cancellationToken);

                _logger.LogInformation(
                    "Reconciliation completed. InvoiceId={InvoiceId}, Status={Status}.",
                    claim.InvoiceId,
                    result.Status);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Failed to reconcile InvoiceId={InvoiceId}. The lease may expire and allow another attempt.",
                    claim.InvoiceId);
            }
        }
    }
}
