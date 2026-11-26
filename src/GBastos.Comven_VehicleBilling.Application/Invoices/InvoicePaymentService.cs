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
    if (invoiceId == Guid.Empty)
      throw new ArgumentException(
          "O identificador da fatura é inválido.",
          nameof(invoiceId));

    // Somente uma requisição consegue iniciar o pagamento.
    var invoice = await _repository.StartPaymentAsync(
        invoiceId,
        cancellationToken);

    if (invoice is null)
    {
      var existingInvoice = await _repository.GetByIdAsync(
          invoiceId,
          cancellationToken);

      if (existingInvoice is null)
        throw new InvalidOperationException(
            "Fatura não encontrada.");

      // Estados que não exigem reconciliação não devem
      // provocar uma nova tentativa de cobrança.
      if (!RequiresReconciliation(existingInvoice.Status))
        return existingInvoice;

      return await ReconcilePaymentAsync(
          existingInvoice,
          cancellationToken);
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
      // Uma falha de comunicação ou cancelamento não prova
      // que o provedor deixou de efetuar a cobrança.
      try
      {
        await _repository.CompletePaymentAsync(
            invoice.Id,
            PaymentOutcome.Unknown,
            CancellationToken.None);
      }
      catch (Exception persistenceException)
      {
        // Preserva as duas causas: falha no provedor
        // e falha ao registrar o estado desconhecido.
        throw new AggregateException(
            "Falha ao processar o pagamento e registrar seu resultado desconhecido.",
            providerException,
            persistenceException);
      }

      // Preserva a exceção original e seu stack trace.
      ExceptionDispatchInfo
          .Capture(providerException)
          .Throw();

      throw;
    }

    // O resultado recebido do provedor é persistido.
    // Se esta persistência falhar, a próxima chamada poderá
    // consultar o provedor pela mesma chave de idempotência.
    return await _repository.CompletePaymentAsync(
        invoice.Id,
        result.Outcome,
        cancellationToken,
        result.ExternalPaymentId);
  }

  private async Task<InvoiceDto> ReconcilePaymentAsync(
      InvoiceDto invoice,
      CancellationToken cancellationToken)
  {
    var idempotencyKey = invoice.Id.ToString("N");

    // Reconciliação consulta o pagamento existente.
    // Nunca inicia uma nova cobrança.
    var result = await _paymentProvider.GetPaymentAsync(
        idempotencyKey,
        cancellationToken);

    if (result is null)
      return invoice;

    return await _repository.CompletePaymentAsync(
        invoice.Id,
        result.Outcome,
        cancellationToken,
        result.ExternalPaymentId);
  }

  private static bool RequiresReconciliation(string status)
      => status == "PaymentUnknown"
         || status == "PaymentProcessing";

  private static PaymentRequest CreatePaymentRequest(
      InvoiceDto invoice)
  {
    var idempotencyKey = invoice.Id.ToString("N");

    return new PaymentRequest(
        invoice.Id,
        invoice.CustomerId,
        invoice.Amount,
        idempotencyKey);
  }
}
