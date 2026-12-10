using Comven_VehicleBilling.Application.Abstractions.Email;
using Comven_VehicleBilling.Infrastructure.Email.Authentication;
using Comven_VehicleBilling.Infrastructure.Email.Configuration;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Comven_VehicleBilling.Infrastructure.Email;

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly MicrosoftTokenProvider _tokenProvider;
    private readonly SmtpEmailOptions _options;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(
        MicrosoftTokenProvider tokenProvider,
        IOptions<SmtpEmailOptions> options,
        ILogger<SmtpEmailSender> logger)
    {
        _tokenProvider = tokenProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<EmailSendResult> SendAsync(
        EmailSendRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Recipient) ||
            string.IsNullOrWhiteSpace(request.Subject) ||
            string.IsNullOrWhiteSpace(request.Body))
        {
            return new EmailSendResult(
                EmailSendStatus.PermanentFailure,
                "Recipient, subject and body are required.");
        }

        MimeMessage message;

        try
        {
            message = new MimeMessage();

            message.From.Add(new MailboxAddress(
                "VehicleBilling",
                _options.SenderAddress));

            message.To.Add(MailboxAddress.Parse(request.Recipient));
            message.Subject = request.Subject;

            message.Headers.Add(
                "X-Correlation-Id",
                request.CorrelationId.ToString("D"));

            message.Body = new TextPart("plain")
            {
                Text = request.Body
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Invalid email message. Recipient: {Recipient}",
                request.Recipient);

            return new EmailSendResult(
                EmailSendStatus.PermanentFailure,
                ex.Message);
        }

        string accessToken;

        try
        {
            accessToken = await _tokenProvider.GetAccessTokenAsync(
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Could not obtain Microsoft OAuth token.");

            return new EmailSendResult(
                EmailSendStatus.TransientFailure,
                ex.Message);
        }

        using var client = new SmtpClient();
        var sendStarted = false;

        try
        {
            await client.ConnectAsync(
                _options.Host,
                _options.Port,
                SecureSocketOptions.StartTls,
                cancellationToken);

            await client.AuthenticateAsync(
                new SaslMechanismOAuth2(
                    _options.SenderAddress,
                    accessToken),
                cancellationToken);

            sendStarted = true;

            await client.SendAsync(
                FormatOptions.Default,
                message,
                cancellationToken);

            _logger.LogInformation(
                "Email accepted by SMTP server. Recipient: {Recipient}, CorrelationId: {CorrelationId}",
                request.Recipient,
                request.CorrelationId);

            return new EmailSendResult(EmailSendStatus.Accepted);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SmtpCommandException ex)
        {
            var statusCode = (int)ex.StatusCode;

            var status = statusCode >= 500 && statusCode < 600
                ? EmailSendStatus.PermanentFailure
                : statusCode >= 400 && statusCode < 500
                    ? EmailSendStatus.TransientFailure
                    : EmailSendStatus.Unknown;

            _logger.LogWarning(
                ex,
                "SMTP command failed. StatusCode: {StatusCode}, Recipient: {Recipient}",
                statusCode,
                request.Recipient);

            return new EmailSendResult(status, ex.Message);
        }
        catch (MailKit.Security.AuthenticationException ex)
        {
            _logger.LogError(
                ex,
                "SMTP OAuth authentication failed.");

            return new EmailSendResult(
                EmailSendStatus.PermanentFailure,
                ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "SMTP delivery failed. Recipient: {Recipient}",
                request.Recipient);

            return new EmailSendResult(
                sendStarted
                    ? EmailSendStatus.Unknown
                    : EmailSendStatus.TransientFailure,
                ex.Message);
        }
        finally
        {
            if (client.IsConnected)
            {
                try
                {
                    await client.DisconnectAsync(
                        true,
                        CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(
                        ex,
                        "SMTP disconnect failed.");
                }
            }
        }
    }
}