using Comven_VehicleBilling.Application.Abstractions.Payments;
using Comven_VehicleBilling.Application.Abstractions.Persistence;
using System.Runtime.ExceptionServices;

namespace Comven_VehicleBilling.Application.Invoices;

public sealed class InvoicePaymentService
{
    private readonly IInvoiceRepository _repository;
    private readonly IPaymentProvider _paymentProvider;

    public InvoicePaymentService(
        IInvoiceRepository repository,
        IPaymentProvider paymentProvider)
    {
        _repository = repository
            ?? throw new ArgumentNullException(nameof(repository));

        _paymentProvider = paymentProvider
            ?? throw new ArgumentNullException(nameof(paymentProvider));
    }

    public async Task<InvoiceDto> PayAsync(
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        ValidateInvoiceId(invoiceId);

        // Este caminho é exclusivo para iniciar um pagamento.
        var invoice = await _repository.StartPaymentAsync(
            invoiceId,
            cancellationToken);

        if (invoice is null)
        {
            var existingInvoice = await _repository.GetByIdAsync(
                invoiceId,
                cancellationToken);

            if (existingInvoice is null)
                throw new InvalidOperationException("Fatura não encontrada.");

            // Não reconcilia automaticamente. A reconciliação exige
            // uma reserva explícita e o LockId correspondente.
            return existingInvoice;
        }

        if (!string.Equals(
                invoice.Status,
                "PaymentProcessing",
                StringComparison.Ordinal))
        {
            return invoice;
        }

        var request = CreatePaymentRequest(invoice);

        PaymentResult result;

        try
        {
            result = await _paymentProvider.ProcessPaymentAsync(
                request,
                cancellationToken);
        }
        catch (Exception providerException)
        {
            // A falha de comunicação não prova que a cobrança falhou.
            try
            {
                await _repository.CompletePaymentAsync(
                    invoice.Id,
                    PaymentOutcome.Unknown,
                    CancellationToken.None);
            }
            catch (Exception persistenceException)
            {
                throw new AggregateException(
                    "Falha ao processar o pagamento e registrar seu resultado desconhecido.",
                    providerException,
                    persistenceException);
            }

            ExceptionDispatchInfo
                .Capture(providerException)
                .Throw();

            throw;
        }

        return await _repository.CompletePaymentAsync(
            invoice.Id,
            result.Outcome,
            cancellationToken,
            result.ExternalPaymentId);
    }

    public async Task<InvoiceDto> ReconcileClaimedAsync(
        Guid invoiceId,
        Guid reconciliationLockId,
        CancellationToken cancellationToken = default)
    {
        ValidateInvoiceId(invoiceId);

        if (reconciliationLockId == Guid.Empty)
        {
            throw new ArgumentException(
                "O identificador do lease de reconciliação é inválido.",
                nameof(reconciliationLockId));
        }

        var invoice = await _repository.GetByIdAsync(
            invoiceId,
            cancellationToken);

        if (invoice is null)
            throw new InvalidOperationException("Fatura não encontrada.");

        if (invoice.Status != "PaymentUnknown" &&
            invoice.Status != "PaymentProcessing")
        {
            return invoice;
        }

        // A consulta e uma eventual nova tentativa usam a mesma chave.
        var idempotencyKey = invoice.Id.ToString("N");

        var result = await _paymentProvider.GetPaymentAsync(
            idempotencyKey,
            cancellationToken);

        if (result is null)
        {
            result = await _paymentProvider.ProcessPaymentAsync(
                CreatePaymentRequest(invoice),
                cancellationToken);
        }

        // O repositório valida o LockId e a validade do lease
        // dentro da transação, antes de alterar a fatura ou o Outbox.
        return await _repository.CompletePaymentAsync(
            invoice.Id,
            result.Outcome,
            cancellationToken,
            result.ExternalPaymentId,
            reconciliationLockId);
    }

    private static void ValidateInvoiceId(Guid invoiceId)
    {
        if (invoiceId == Guid.Empty)
        {
            throw new ArgumentException(
                "O identificador da fatura é inválido.",
                nameof(invoiceId));
        }
    }

    private static PaymentRequest CreatePaymentRequest(
        InvoiceDto invoice)
    {
        return new PaymentRequest(
            invoice.Id,
            invoice.CustomerId,
            invoice.Amount,
            invoice.Id.ToString("N"));
    }
}
