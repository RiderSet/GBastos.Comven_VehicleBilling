using System.Globalization;
using Comven_VehicleBilling.Application.Abstractions.Persistence;

namespace Comven_VehicleBilling.Application.EmailNotifications;

public sealed class PaymentEmailNotificationService
{
    private readonly ICustomerRepository _customerRepository;
    private readonly IEmailNotificationRepository _notificationRepository;
    private readonly TimeProvider _timeProvider;

    public PaymentEmailNotificationService(
        ICustomerRepository customerRepository,
        IEmailNotificationRepository notificationRepository,
        TimeProvider timeProvider)
    {
        _customerRepository = customerRepository
            ?? throw new ArgumentNullException(nameof(customerRepository));

        _notificationRepository = notificationRepository
            ?? throw new ArgumentNullException(nameof(notificationRepository));

        _timeProvider = timeProvider
            ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<bool> RegisterAsync(
        PaymentEmailNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidateRequest(request);

        var customer = await _customerRepository.GetByIdAsync(
            request.CustomerId,
            cancellationToken);

        if (customer is null)
            throw new InvalidOperationException(
                $"Cliente {request.CustomerId} não encontrado.");

        if (string.IsNullOrWhiteSpace(customer.Email))
            throw new InvalidOperationException(
                $"Cliente {request.CustomerId} não possui email cadastrado.");

        var (subject, body) = CreateEmailContent(
            customer.Name,
            request);

        var notification = new EmailNotificationDraft(
            request.EventId,
            request.InvoiceId,
            request.CustomerId,
            request.NotificationType,
            customer.Email.Trim(),
            subject,
            body,
            _timeProvider.GetUtcNow());

        return await _notificationRepository.TryAddAsync(
            notification,
            cancellationToken);
    }

    private static void ValidateRequest(
        PaymentEmailNotificationRequest request)
    {
        if (request.EventId == Guid.Empty)
            throw new ArgumentException("EventId inválido.");

        if (request.InvoiceId == Guid.Empty)
            throw new ArgumentException("InvoiceId inválido.");

        if (request.CustomerId == Guid.Empty)
            throw new ArgumentException("CustomerId inválido.");

        if (request.Amount <= 0)
            throw new ArgumentException("O valor da fatura deve ser positivo.");

        if (!Enum.IsDefined(request.NotificationType))
            throw new ArgumentException("Tipo de notificação inválido.");
    }

    private static (string Subject, string Body) CreateEmailContent(
        string customerName,
        PaymentEmailNotificationRequest request)
    {
        var amount = request.Amount.ToString(
            "C",
            CultureInfo.GetCultureInfo("pt-BR"));

        var occurredAt = request.OccurredAt
            .ToUniversalTime()
            .ToString(
                "dd/MM/yyyy HH:mm 'UTC'",
                CultureInfo.InvariantCulture);

        return request.NotificationType switch
        {
            PaymentEmailNotificationType.InvoicePaid => (
                "Pagamento confirmado - VehicleBilling",
                $"""
                Olá, {customerName}.

                Informamos que o pagamento da sua fatura foi confirmado.

                Fatura: {request.InvoiceId}
                Valor: {amount}
                Data do evento: {occurredAt}

                Obrigado por utilizar o VehicleBilling.
                """),

            PaymentEmailNotificationType.InvoicePaymentFailed => (
                "Não foi possível confirmar o pagamento - VehicleBilling",
                $"""
                Olá, {customerName}.

                Não foi possível concluir o pagamento da sua fatura.

                Fatura: {request.InvoiceId}
                Valor: {amount}
                Data do evento: {occurredAt}

                Entre em contato com o atendimento para obter mais informações.
                """),

            PaymentEmailNotificationType.InvoicePaymentUnknown => (
                "Pagamento em análise - VehicleBilling",
                $"""
                Olá, {customerName}.

                O resultado do pagamento da sua fatura ainda não pôde ser confirmado.

                Fatura: {request.InvoiceId}
                Valor: {amount}
                Data do evento: {occurredAt}

                Estamos verificando a situação. Evite realizar um novo pagamento
                até que o resultado seja confirmado.
                """),

            _ => throw new ArgumentOutOfRangeException(
                nameof(request.NotificationType))
        };
    }
}
