using Comven_VehicleBilling.Infrastructure.PaymentsProvider;
using Comven_VehicleBilling.Application.Abstractions.Payments;
using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.Abstractions.Billing;
using Comven_VehicleBilling.Infrastructure.BillingsProvider;
using Comven_VehicleBilling.Infrastructure.Inbox;
using Comven_VehicleBilling.Infrastructure.Mensageria;
using Comven_VehicleBilling.Infrastructure.Outbox;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Comven_VehicleBilling.Infrastructure.Persistence;

public static class DependencyInjection
{
  public static IServiceCollection AddInfrastructure(
      this IServiceCollection services,
      IConfiguration configuration)
  {
    AddPersistence(services, configuration);

    services.AddScoped<IUnitOfWork, UnitOfWork>();

    services.AddScoped<OutboxRepository>();
    services.AddScoped<InboxRepository>();
    services.AddSingleton<IBillingProvider, BillingProvider>();
        services.AddSingleton<IPaymentProvider, PaymentProvider>();
    services.AddSingleton<RabbitMqPublisher>();
    services.AddScoped<ICustomerRepository, CustomerRepository>();
    services.AddScoped<IBalanceCreditRepository, BalanceCreditRepository>();
    services.AddScoped<IOperationRepository, OperationRepository>();
    services.AddSingleton<TimeProvider>(TimeProvider.System);
    services.AddScoped<IInvoiceRepository, InvoiceRepository>();
    services.AddScoped<IStatementRepository, StatementRepository>();
    services.AddScoped<IEmailNotificationRepository, EmailNotificationRepository>();

    return services;
  }

  private static void AddPersistence(
      IServiceCollection services,
      IConfiguration configuration)
  {
    var connectionString =
        configuration.GetConnectionString("DefaultConnection");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
      throw new InvalidOperationException(
          "A connectionstring 'DefaultConnection' nÃƒÂ£o foi configurada.");
    }

    services.AddDbContextFactory<VehicleBillingDbContext>(options =>
    options.UseNpgsql(connectionString));
  }
}





