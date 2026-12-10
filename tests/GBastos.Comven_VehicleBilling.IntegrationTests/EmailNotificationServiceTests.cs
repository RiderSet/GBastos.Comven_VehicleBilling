using Comven_VehicleBilling.Application.EmailNotifications;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.EmailNotifications;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.IntegrationTests;

[Collection("PostgreSQL integration tests")]
public sealed class EmailNotificationServiceTests
{
  [Fact]
  public async Task RegisterAsync_ShouldPersistNotification_AndBeIdempotent()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(
        string.IsNullOrWhiteSpace(connectionString),
        "Configure VEHICLE_BILLING_TEST_CONNECTION_STRING.");

    var connection = new Npgsql.NpgsqlConnectionStringBuilder(
        connectionString);

    Assert.Equal("vehicle_billing_test", connection.Database);

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var eventId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();

    var expectedCreatedAt = new DateTimeOffset(
        2026, 12, 8, 15, 0, 0, TimeSpan.Zero);

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      var customer = new Customer(
          customerId,
          "Email Integration Test",
          CustomerPlan.Prepaid,
          Money.Zero,
          expectedCreatedAt,
          "12345678901",
          "email.integration@test.local");

      db.Customers.Add(customer);
      await db.SaveChangesAsync();

      var customerRepository = new CustomerRepository(db);
      var notificationRepository = new EmailNotificationRepository(db, new FixedTimeProvider(expectedCreatedAt));

      var service = new PaymentEmailNotificationService(
          customerRepository,
          notificationRepository,
          new FixedTimeProvider(expectedCreatedAt));

      var request = new PaymentEmailNotificationRequest(
          eventId,
          invoiceId,
          customerId,
          125.50m,
          PaymentEmailNotificationType.InvoicePaid,
          expectedCreatedAt);

      var firstResult = await service.RegisterAsync(request);
      var secondResult = await service.RegisterAsync(request);

      Assert.True(firstResult);
      Assert.False(secondResult);

      var notification = await db.EmailNotifications
          .AsNoTracking()
          .SingleAsync(x =>
              x.EventId == eventId &&
              x.NotificationType ==
                  PaymentEmailNotificationType.InvoicePaid);

      Assert.Equal(invoiceId, notification.InvoiceId);
      Assert.Equal(customerId, notification.CustomerId);

      Assert.Equal(
          "email.integration@test.local",
          notification.RecipientEmail);

      Assert.Equal(
          "Pagamento confirmado - VehicleBilling",
          notification.Subject);

      Assert.Contains("Email Integration Test", notification.Body);
      Assert.Contains("125,50", notification.Body);

      Assert.Equal(
          EmailNotificationStatus.Pending,
          notification.Status);

      Assert.Equal(0, notification.AttemptCount);
      Assert.Equal(expectedCreatedAt, notification.CreatedAt);

      var notificationCount = await db.EmailNotifications
          .CountAsync(x => x.EventId == eventId);

      Assert.Equal(1, notificationCount);
    }
    finally
    {
      await db.EmailNotifications
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Customers
          .Where(x => x.Id == customerId)
          .ExecuteDeleteAsync();
    }
  }

  private sealed class FixedTimeProvider : TimeProvider
  {
    private readonly DateTimeOffset _utcNow;

    public FixedTimeProvider(DateTimeOffset utcNow)
    {
      _utcNow = utcNow;
    }

    public override DateTimeOffset GetUtcNow()
        => _utcNow;
  }
}
