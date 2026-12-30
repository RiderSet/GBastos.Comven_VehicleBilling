using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.IntegrationTests.Persistence;

[Collection("PostgreSQL integration tests")]
public sealed class BalanceCreditValidationTests
{
  private const decimal InitialBalance = 120.01m;

  private static VehicleBillingDbContext CreateDbContext()
  {
    var connectionString = Environment.GetEnvironmentVariable(
        "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
      throw new InvalidOperationException(
          "Defina VEHICLE_BILLING_TEST_CONNECTION_STRING " +
          "para um banco PostgreSQL exclusivo de testes.");
    }

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    return new VehicleBillingDbContext(options);
  }

  private static async Task<Guid> CreateCustomerAsync()
  {
    var customerId = Guid.NewGuid();

    var customer = new Customer(
        customerId,
        $"Balance Credit Validation {customerId:N}",
        CustomerPlan.Prepaid,
        Money.Of(InitialBalance),
        DateTimeOffset.UtcNow);

    await using var db = CreateDbContext();

    db.Customers.Add(customer);
    await db.SaveChangesAsync();

    return customerId;
  }

  private static async Task CleanupAsync(
      IEnumerable<Guid> customerIds,
      IEnumerable<string> externalReferences)
  {
    var ids = customerIds.Distinct().ToArray();
    var references = externalReferences.Distinct().ToArray();

    await using var db = CreateDbContext();

    var credits = await db.BalanceCredits
        .Where(credit =>
            ids.Contains(credit.CustomerId) ||
            references.Contains(credit.ExternalReference))
        .ToListAsync();

    var creditIds = credits
        .Select(credit => credit.Id)
        .ToArray();

    var ledgerEntries = await db.LedgerEntries
        .Where(entry =>
            entry.BalanceCreditId.HasValue &&
            creditIds.Contains(entry.BalanceCreditId.Value))
        .ToListAsync();

    db.LedgerEntries.RemoveRange(ledgerEntries);
    db.BalanceCredits.RemoveRange(credits);

    var customers = await db.Customers
        .Where(customer => ids.Contains(customer.Id))
        .ToListAsync();

    db.Customers.RemoveRange(customers);

    await db.SaveChangesAsync();
  }

  [Fact]
  public async Task CreditAsync_must_reject_empty_customer_id()
  {
    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    var exception = await Assert.ThrowsAsync<ArgumentException>(
        () => repository.CreditAsync(
            Guid.Empty,
            $"credit-{Guid.NewGuid():N}",
            10.00m));

    Assert.Equal("customerId", exception.ParamName);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public async Task CreditAsync_must_reject_empty_external_reference(
      string? externalReference)
  {
    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    var exception = await Assert.ThrowsAsync<ArgumentException>(
        () => repository.CreditAsync(
            Guid.NewGuid(),
            externalReference!,
            10.00m));

    Assert.Equal("externalReference", exception.ParamName);
  }

  [Fact]
  public async Task CreditAsync_must_reject_external_reference_longer_than_200_characters()
  {
    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    var externalReference = new string('A', 201);

    var exception = await Assert.ThrowsAsync<ArgumentException>(
        () => repository.CreditAsync(
            Guid.NewGuid(),
            externalReference,
            10.00m));

    Assert.Equal("externalReference", exception.ParamName);
  }

  [Theory]
  [InlineData(0.00)]
  [InlineData(-10.00)]
  public async Task CreditAsync_must_reject_zero_or_negative_amount(
      decimal amount)
  {
    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
        () => repository.CreditAsync(
            Guid.NewGuid(),
            $"credit-{Guid.NewGuid():N}",
            amount));
  }

  [Fact]
  public async Task CreditAsync_must_reject_customer_that_does_not_exist()
  {
    var customerId = Guid.NewGuid();
    var externalReference = $"credit-{Guid.NewGuid():N}";

    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    await Assert.ThrowsAsync<KeyNotFoundException>(
        () => repository.CreditAsync(
            customerId,
            externalReference,
            10.00m));

    Assert.False(
        await db.BalanceCredits.AnyAsync(
            credit => credit.ExternalReference == externalReference));
  }

  [Fact]
  public async Task CreditAsync_must_trim_external_reference()
  {
    var customerId = await CreateCustomerAsync();

    const string normalizedReference = "credit-trim-validation";
    const decimal amount = 35.00m;

    try
    {
      var firstResult = await CreateCreditAsync(
          customerId,
          $"  {normalizedReference}  ",
          amount);

      var secondResult = await CreateCreditAsync(
          customerId,
          normalizedReference,
          amount);

      Assert.False(firstResult.AlreadyProcessed);
      Assert.True(secondResult.AlreadyProcessed);

      Assert.Equal(firstResult.CreditId, secondResult.CreditId);

      Assert.Equal(
          InitialBalance + amount,
          secondResult.Balance);

      await using var verifyDb = CreateDbContext();

      var credits = await verifyDb.BalanceCredits
          .Where(credit =>
              credit.ExternalReference == normalizedReference)
          .ToListAsync();

      Assert.Single(credits);

      Assert.Equal(
          normalizedReference,
          credits[0].ExternalReference);

      var ledgerEntries = await verifyDb.LedgerEntries
          .CountAsync(entry =>
              entry.BalanceCreditId == firstResult.CreditId);

      Assert.Equal(1, ledgerEntries);
    }
    finally
    {
      await CleanupAsync(
          new[] { customerId },
          new[] { normalizedReference });
    }
  }

  private static async Task<Comven_VehicleBilling.Application.BalanceCredits.BalanceCreditResult>
      CreateCreditAsync(
          Guid customerId,
          string externalReference,
          decimal amount)
  {
    await using var db = CreateDbContext();

    var repository = new BalanceCreditRepository(db);

    return await repository.CreditAsync(
        customerId,
        externalReference,
        amount);
  }
}
