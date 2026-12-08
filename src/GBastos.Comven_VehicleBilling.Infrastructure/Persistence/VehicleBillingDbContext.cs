using Comven_VehicleBilling.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Comven_VehicleBilling.Infrastructure.PaymentsProvider;
using InboxMessage = Comven_VehicleBilling.Infrastructure.Inbox.InboxMessage;
using OutboxMessage = Comven_VehicleBilling.Infrastructure.Outbox.OutboxMessage;
using EmailNotification = Comven_VehicleBilling.Infrastructure.EmailNotifications.EmailNotification;

public sealed class VehicleBillingDbContext : DbContext
{
  public VehicleBillingDbContext(
      DbContextOptions<VehicleBillingDbContext> options)
      : base(options)
  {
  }

  public DbSet<Customer> Customers => Set<Customer>();
  public DbSet<Operation> Operations => Set<Operation>();
  public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
  public DbSet<Invoice> Invoices => Set<Invoice>();
  public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();
  public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
  public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
  public DbSet<EmailNotification> EmailNotifications => Set<EmailNotification>();
  public DbSet<BalanceCredit> BalanceCredits => Set<BalanceCredit>();

  public DbSet<PaymentProviderTransaction>
    PaymentProviderTransactions =>
        Set<PaymentProviderTransaction>();

  protected override void OnModelCreating(ModelBuilder modelBuilder)
  {
    base.OnModelCreating(modelBuilder);

    modelBuilder.ApplyConfigurationsFromAssembly(
        typeof(VehicleBillingDbContext).Assembly);
  }
}

