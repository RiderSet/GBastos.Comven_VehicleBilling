using System.Text.Json;
using Comven_VehicleBilling.Application.EmailNotifications;

namespace Comven_VehicleBilling.WorkerService.Events;

public sealed class PaymentEmailNotificationHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ILogger<PaymentEmailNotificationHandler> _logger;
    private readonly PaymentEmailNotificationService _notificationService;

    public PaymentEmailNotificationHandler(
        ILogger<PaymentEmailNotificationHandler> logger,
        PaymentEmailNotificationService notificationService)
    {
        _logger = logger;
        _notificationService = notificationService;
    }

    public async Task HandleAsync(
        ReadOnlyMemory<byte> body,
        string messageType,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        PaymentEmailNotificationEvent? message;

        try
        {
            message = JsonSerializer.Deserialize<PaymentEmailNotificationEvent>(
                body.Span,
                JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new PermanentMessageException(
                "O payload do evento financeiro não contém JSON válido.",
                exception);
        }

        if (message is null ||
            message.EventId == Guid.Empty ||
            message.InvoiceId == Guid.Empty ||
            message.CustomerId == Guid.Empty ||
            message.Amount <= 0 ||
            string.IsNullOrWhiteSpace(message.Status) ||
            message.OccurredAt == default)
        {
            throw new PermanentMessageException(
                "O payload do evento financeiro contém campos obrigatórios inválidos.");
        }

        var expected = messageType switch
        {
            "InvoicePaid.v1" => (
                Status: "Paid",
                NotificationType: PaymentEmailNotificationType.InvoicePaid),

            "InvoicePaymentFailed.v1" => (
                Status: "PaymentFailed",
                NotificationType: PaymentEmailNotificationType.InvoicePaymentFailed),

            "InvoicePaymentUnknown.v1" => (
                Status: "PaymentUnknown",
                NotificationType: PaymentEmailNotificationType.InvoicePaymentUnknown),

            _ => throw new PermanentMessageException(
                $"Tipo de evento financeiro não suportado: {messageType}.")
        };

        if (!string.Equals(
                message.Status,
                expected.Status,
                StringComparison.Ordinal))
        {
            throw new PermanentMessageException(
                $"Status {message.Status} incompatível com o evento {messageType}. " +
                $"Status esperado: {expected.Status}.");
        }

        var registered = await _notificationService.RegisterAsync(
            new PaymentEmailNotificationRequest(
                message.EventId,
                message.InvoiceId,
                message.CustomerId,
                message.Amount,
                expected.NotificationType,
                message.OccurredAt),
            cancellationToken);

        _logger.LogInformation(
            registered
                ? "Notificação de pagamento registrada. EventId={EventId}, InvoiceId={InvoiceId}, Type={NotificationType}."
                : "Notificação de pagamento já registrada. EventId={EventId}, InvoiceId={InvoiceId}, Type={NotificationType}.",
            message.EventId,
            message.InvoiceId,
            expected.NotificationType);
    }
}
