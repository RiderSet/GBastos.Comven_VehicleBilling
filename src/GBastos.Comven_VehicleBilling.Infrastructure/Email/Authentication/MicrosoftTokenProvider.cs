using Comven_VehicleBilling.Infrastructure.Email.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Comven_VehicleBilling.Infrastructure.Email.Authentication;

public sealed class MicrosoftTokenProvider
{
    private const string Authority =
        "https://login.microsoftonline.com/consumers";

    private static readonly string[] Scopes =
    [
        "https://outlook.office.com/SMTP.Send",
        "offline_access"
    ];

    private readonly SmtpEmailOptions _options;
    private readonly ILogger<MicrosoftTokenProvider> _logger;
    private readonly Lazy<Task<MsalClientState>> _clientState;

    public MicrosoftTokenProvider(
        IOptions<SmtpEmailOptions> options,
        ILogger<MicrosoftTokenProvider> logger)
    {
        _options = options.Value;
        _logger = logger;
        _clientState = new Lazy<Task<MsalClientState>>(InitializeAsync);
    }

    public async Task<string> GetAccessTokenAsync(
        CancellationToken cancellationToken = default)
    {
        var state = await _clientState.Value;
        var accounts = await state.Application.GetAccountsAsync();

        var account = accounts.FirstOrDefault(x =>
            string.Equals(
                x.Username,
                _options.SenderAddress,
                StringComparison.OrdinalIgnoreCase));

        if (account is null)
        {
            throw new InvalidOperationException(
                $"A conta '{_options.SenderAddress}' ainda não foi autenticada. " +
                "Execute AuthenticateInteractivelyAsync primeiro.");
        }

        try
        {
            var result = await state.Application
                .AcquireTokenSilent(Scopes, account)
                .ExecuteAsync(cancellationToken);

            return result.AccessToken;
        }
        catch (MsalUiRequiredException ex)
        {
            throw new InvalidOperationException(
                "A autenticação Microsoft precisa ser renovada. " +
                "Execute AuthenticateInteractivelyAsync.",
                ex);
        }
    }

    public async Task AuthenticateInteractivelyAsync(
        CancellationToken cancellationToken = default)
    {
        var state = await _clientState.Value;

        _logger.LogWarning(
            "Iniciando autenticação Microsoft para {SenderAddress}.",
            _options.SenderAddress);

        var result = await state.Application
            .AcquireTokenWithDeviceCode(
                Scopes,
                deviceCodeResult =>
                {
                    _logger.LogWarning(
                        "{DeviceCodeMessage}",
                        deviceCodeResult.Message);

                    return Task.CompletedTask;
                })
            .ExecuteAsync(cancellationToken);

        if (!string.Equals(
            result.Account?.Username,
            _options.SenderAddress,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "A conta autenticada não corresponde ao endereço remetente configurado.");
        }

        _logger.LogInformation(
            "Autenticação Microsoft concluída para {SenderAddress}.",
            _options.SenderAddress);
    }

    private async Task<MsalClientState> InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_options.ClientId))
        {
            throw new InvalidOperationException(
                "Email:Smtp:ClientId não foi configurado.");
        }

        if (string.IsNullOrWhiteSpace(_options.SenderAddress))
        {
            throw new InvalidOperationException(
                "Email:Smtp:SenderAddress não foi configurado.");
        }

        var cacheDirectory = string.IsNullOrWhiteSpace(
            _options.CacheDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "VehicleBilling",
                "MsalCache")
            : Environment.ExpandEnvironmentVariables(
                _options.CacheDirectory);

        Directory.CreateDirectory(cacheDirectory);

        var httpClientFactory = new VehicleBillingMsalHttpClientFactory();

        var application = PublicClientApplicationBuilder
            .Create(_options.ClientId)
            .WithAuthority(Authority)
            .WithHttpClientFactory(httpClientFactory)
            .Build();

        var storageProperties =
            new StorageCreationPropertiesBuilder(
                "VehicleBilling.msalcache",
                cacheDirectory)
            .Build();

        var cacheHelper = await MsalCacheHelper.CreateAsync(
            storageProperties,
            null);

        cacheHelper.RegisterCache(application.UserTokenCache);
        cacheHelper.VerifyPersistence();

        _logger.LogInformation(
            "Cache persistente MSAL inicializado em {CacheDirectory}.",
            cacheDirectory);

        return new MsalClientState(
            application,
            cacheHelper,
            httpClientFactory);
    }

    private sealed record MsalClientState(
        IPublicClientApplication Application,
        MsalCacheHelper CacheHelper,
        VehicleBillingMsalHttpClientFactory HttpClientFactory);
}

