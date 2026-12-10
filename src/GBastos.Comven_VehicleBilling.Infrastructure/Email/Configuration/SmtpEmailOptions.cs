namespace Comven_VehicleBilling.Infrastructure.Email.Configuration;

public sealed class SmtpEmailOptions
{
    public const string SectionName = "Email:Smtp";

    public string Host { get; set; } = "smtp-mail.outlook.com";

    public int Port { get; set; } = 587;

    public string SenderAddress { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string CacheDirectory { get; set; } = string.Empty;
}
