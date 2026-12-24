using Comven_VehicleBilling.Infrastructure.Persistence;
using Comven_VehicleBilling.Infrastructure.Email.Authentication;
using Comven_VehicleBilling.Worker.Workers;
using Comven_VehicleBilling.WorkerService;
using Comven_VehicleBilling.Application;
using Comven_VehicleBilling.WorkerService.Events;

static string? FindEnvFile()
{
    var directory = new DirectoryInfo(
        Directory.GetCurrentDirectory());

    while (directory is not null)
    {
        var envPath = Path.Combine(directory.FullName, ".env");

        if (File.Exists(envPath))
            return envPath;

        directory = directory.Parent;
    }

    return null;
}

var envFile = FindEnvFile();

if (envFile is null)
{
    throw new FileNotFoundException(
        "Arquivo .env nÃƒÆ’Ã‚Â£o encontrado na raiz do repositÃƒÆ’Ã‚Â³rio.");
}

DotNetEnv.Env.Load(envFile);

var builder = Host.CreateApplicationBuilder(args);

builder.Configuration
    .AddJsonFile(
        "appsettings.json",
        optional: true,
        reloadOnChange: true)
    .AddEnvironmentVariables();

// Registra os serviÃ§os da camada Application.
builder.Services.AddApplication();

// Registra PostgreSQL, repositÃ³rios, provedores e RabbitMQ.
builder.Services.AddInfrastructure(builder.Configuration);

// Utiliza o mesmo relÃ³gio simulado da API durante os testes funcionais.
if (builder.Environment.IsDevelopment())
{
  var simulatedNow = builder.Configuration[
      "VEHICLE_BILLING_TEST_NOW_UTC"];

  if (!string.IsNullOrWhiteSpace(simulatedNow))
  {
    builder.Services.AddSingleton<TimeProvider>(
        new DevelopmentTimeProvider(simulatedNow));
  }
}

// Handlers e consumidores de mensagens.
builder.Services.AddScoped<IOperationCreatedHandler, OperationCreatedHandler>();
builder.Services.AddScoped<OperationRefundedHandler>();
builder.Services.AddScoped<InvoiceCreatedHandler>();
builder.Services.AddScoped<SupplementaryInvoiceCreatedHandler>();
builder.Services.AddScoped<PaymentEmailNotificationHandler>();

// ConfiguraÃ§Ãµes centralizadas do consumidor RabbitMQ.
builder.Services.AddSingleton<RabbitMqConsumerOptions>(serviceProvider =>
    RabbitMqConsumerOptions.FromConfiguration(
        serviceProvider.GetRequiredService<IConfiguration>()));
// Publica eventos da Outbox e consome eventos com Inbox/idempotÃƒÆ’Ã‚Âªncia.
builder.Services.AddHostedService<OutboxWorker>();
builder.Services.AddHostedService<RabbitMqConsumer>();

// Consumidor independente dos eventos financeiros.
builder.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(
    serviceProvider => new RabbitMqConsumer(
        serviceProvider.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(),
        serviceProvider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RabbitMqConsumer>>(),
        RabbitMqConsumerOptions.FromConfiguration(
            serviceProvider.GetRequiredService<IConfiguration>(),
            payment: true)));
builder.Services.AddHostedService<InvoiceReconciliationWorker>();
builder.Services.AddHostedService<EmailNotificationWorker>();

var host = builder.Build();

// Autenticação Microsoft sob demanda, sem iniciar os workers.
if (Array.Exists(
    args,
    argument => string.Equals(
        argument,
        "--authenticate-email",
        StringComparison.OrdinalIgnoreCase)))
{
    using var scope = host.Services.CreateScope();

    var tokenProvider = scope.ServiceProvider
        .GetRequiredService<MicrosoftTokenProvider>();

    await tokenProvider.AuthenticateInteractivelyAsync();

    return;
}

await host.RunAsync();
