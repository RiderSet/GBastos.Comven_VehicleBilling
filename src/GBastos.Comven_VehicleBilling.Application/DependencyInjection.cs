using Comven_VehicleBilling.Application.BalanceCredits;
using Comven_VehicleBilling.Application.Customers;
using Comven_VehicleBilling.Application.Invoices;
using Comven_VehicleBilling.Application.Operations;
using Comven_VehicleBilling.Application.Statements;
using Comven_VehicleBilling.Application.EmailNotifications;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Comven_VehicleBilling.Application;

public static class DependencyInjection
{
  public static IServiceCollection AddApplication(
      this IServiceCollection services)
  {
    services.AddScoped<CustomerService>();
    services.AddScoped<OperationService>();
    services.AddScoped<StatementService>();
    services.AddScoped<InvoiceService>();
    services.AddScoped<InvoicePaymentService>();
    services.AddScoped<BalanceCreditService>();
    services.AddScoped<PaymentEmailNotificationService>();

    services.AddValidatorsFromAssemblyContaining<OperationService>();

    return services;
  }
}

