using Comven_VehicleBilling.Application.Abstractions.Email;
using Comven_VehicleBilling.Application.Abstractions.Persistence;

namespace Comven_VehicleBilling.WorkerService;

public sealed class EmailNotificationWorker : BackgroundService
{
    private const int BatchSize = 10;
    private const int MaxAttempts = 5;

    private static readonly TimeSpan PollingInterval =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan LeaseDuration =
        TimeSpan.FromMinutes(5);

    private static readonly TimeSpan InitialRetryDelay =
        TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaximumRetryDelay =
        TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmailNotificationWorker> _logger;
    private readonly TimeProvider _timeProvider;

    public EmailNotificationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<EmailNotificationWorker> logger,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Email notification worker started.");

        using var timer = new PeriodicTimer(PollingInterval);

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
                    "Email notification worker cycle failed.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation(
            "Email notification worker stopped.");
    }

    private async Task ProcessBatchAsync(
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        var repository = scope.ServiceProvider
            .GetRequiredService<IEmailNotificationRepository>();

        var expiredCount =
            await repository.MarkExpiredProcessingAsUnknownAsync(
                cancellationToken);

        if (expiredCount > 0)
        {
            _logger.LogWarning(
                "{Count} expired email notification(s) marked as Unknown.",
                expiredCount);
        }

        var claims = await repository.ClaimPendingAsync(
            BatchSize,
            LeaseDuration,
            cancellationToken);

        if (claims.Count == 0)
            return;

        _logger.LogInformation(
            "{Count} email notification(s) claimed.",
            claims.Count);

        var emailSender = scope.ServiceProvider
            .GetRequiredService<IEmailSender>();

        foreach (var claim in claims)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await ProcessClaimAsync(
                repository,
                emailSender,
                claim,
                cancellationToken);
        }
    }

    private async Task ProcessClaimAsync(
        IEmailNotificationRepository repository,
        IEmailSender emailSender,
        EmailNotificationClaim claim,
        CancellationToken cancellationToken)
    {
        try
        {
            var request = new EmailSendRequest(
                claim.RecipientEmail,
                claim.Subject,
                claim.Body,
                claim.NotificationId);

            var result = await emailSender.SendAsync(
                request,
                cancellationToken);

            if (result is null)
            {
                await MarkUnknownAsync(
                    repository,
                    claim,
                    "O provedor de e-mail retornou resultado nulo.",
                    cancellationToken);

                return;
            }

            switch (result.Status)
            {
                case EmailSendStatus.Accepted:
                    await MarkSentAsync(
                        repository,
                        claim,
                        cancellationToken);
                    break;

                case EmailSendStatus.TransientFailure:
                    await HandleTransientFailureAsync(
                        repository,
                        claim,
                        result.ErrorMessage,
                        cancellationToken);
                    break;

                case EmailSendStatus.PermanentFailure:
                    await MarkFailedAsync(
                        repository,
                        claim,
                        result.ErrorMessage ??
                            "Falha permanente no envio do e-mail.",
                        cancellationToken);
                    break;

                case EmailSendStatus.Unknown:
                default:
                    await MarkUnknownAsync(
                        repository,
                        claim,
                        result.ErrorMessage ??
                            "Resultado do envio SMTP desconhecido.",
                        cancellationToken);
                    break;
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // O resultado do SMTP pode ser desconhecido.
            // O lease expirado será convertido em Unknown.
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Unexpected email sending error. NotificationId={NotificationId}.",
                claim.NotificationId);

            await MarkUnknownAsync(
                repository,
                claim,
                $"Erro inesperado durante o envio: {exception.Message}",
                cancellationToken);
        }
    }

    private async Task MarkSentAsync(
        IEmailNotificationRepository repository,
        EmailNotificationClaim claim,
        CancellationToken cancellationToken)
    {
        var updated = await repository.MarkSentAsync(
            claim.NotificationId,
            claim.LockId,
            cancellationToken);

        if (updated)
        {
            _logger.LogInformation(
                "Email notification sent. NotificationId={NotificationId}.",
                claim.NotificationId);
        }
        else
        {
            LogLeaseRejected(claim.NotificationId, "Sent");
        }
    }

    private async Task HandleTransientFailureAsync(
        IEmailNotificationRepository repository,
        EmailNotificationClaim claim,
        string? error,
        CancellationToken cancellationToken)
    {
        var errorMessage = error ??
            "Falha transitória no envio do e-mail.";

        if (claim.AttemptCount >= MaxAttempts)
        {
            await MarkFailedAsync(
                repository,
                claim,
                $"Limite de {MaxAttempts} tentativas atingido. {errorMessage}",
                cancellationToken);

            return;
        }

        var exponent = Math.Clamp(claim.AttemptCount - 1, 0, 10);

        var delaySeconds = Math.Min(
            MaximumRetryDelay.TotalSeconds,
            InitialRetryDelay.TotalSeconds * Math.Pow(2, exponent));

        var nextAttemptAt = _timeProvider.GetUtcNow().AddSeconds(delaySeconds);

        var updated = await repository.ScheduleRetryAsync(
            claim.NotificationId,
            claim.LockId,
            nextAttemptAt,
            errorMessage,
            cancellationToken);

        if (updated)
        {
            _logger.LogWarning(
                "Transient email failure. NotificationId={NotificationId}, " +
                "Attempt={Attempt}, NextAttemptAt={NextAttemptAt}.",
                claim.NotificationId,
                claim.AttemptCount,
                nextAttemptAt);
        }
        else
        {
            LogLeaseRejected(claim.NotificationId, "Retry");
        }
    }

    private async Task MarkFailedAsync(
        IEmailNotificationRepository repository,
        EmailNotificationClaim claim,
        string error,
        CancellationToken cancellationToken)
    {
        var updated = await repository.MarkFailedAsync(
            claim.NotificationId,
            claim.LockId,
            error,
            cancellationToken);

        if (updated)
        {
            _logger.LogError(
                "Email notification permanently failed. NotificationId={NotificationId}.",
                claim.NotificationId);
        }
        else
        {
            LogLeaseRejected(claim.NotificationId, "Failed");
        }
    }

    private async Task MarkUnknownAsync(
        IEmailNotificationRepository repository,
        EmailNotificationClaim claim,
        string error,
        CancellationToken cancellationToken)
    {
        var updated = await repository.MarkUnknownAsync(
            claim.NotificationId,
            claim.LockId,
            error,
            cancellationToken);

        if (updated)
        {
            _logger.LogWarning(
                "Email notification result is Unknown. " +
                "Automatic retry disabled. NotificationId={NotificationId}.",
                claim.NotificationId);
        }
        else
        {
            LogLeaseRejected(claim.NotificationId, "Unknown");
        }
    }

    private void LogLeaseRejected(
        Guid notificationId,
        string operation)
    {
        _logger.LogWarning(
            "Could not update email notification to {Operation}. " +
            "The lease may have expired or been replaced. " +
            "NotificationId={NotificationId}.",
            operation,
            notificationId);
    }
}

