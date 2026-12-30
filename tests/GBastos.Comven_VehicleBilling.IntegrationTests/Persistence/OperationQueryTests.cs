using Comven_VehicleBilling.Application.Operations;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Persistence;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Comven_VehicleBilling.IntegrationTests.Persistence;

[Collection("PostgreSQL integration tests")]
public sealed class OperationQueryTests
{
  private static VehicleBillingDbContext CreateDbContext()
  {
    var connectionString =
        Environment.GetEnvironmentVariable("VEHICLE_BILLING_TEST_CONNECTION_STRING");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
      throw new InvalidOperationException(
          "A variÃ¡vel VEHICLE_BILLING_TEST_CONNECTION_STRING nÃ£o foi definida.");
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
        $"Operation Query Test {customerId:N}",
        CustomerPlan.Prepaid,
        Money.Of(1000.00m),
        DateTimeOffset.UtcNow);

    await using var db = CreateDbContext();

    db.Customers.Add(customer);
    await db.SaveChangesAsync();

    return customerId;
  }

  private static CreateOperationCommand NewCommand(
      Guid customerId,
      OperationType operationType,
      decimal amount = 10.00m)
  {
    return new CreateOperationCommand(
        Guid.NewGuid(),
        customerId,
        operationType.ToString(),
        amount);
  }

  private static async Task<OperationDto> CreateOperationAsync(
      Guid customerId,
      OperationType operationType,
      decimal amount = 10.00m)
  {
    await using var db = CreateDbContext();

    var repository = new OperationRepository(db, System.TimeProvider.System);

    return await repository.CreateAsync(
        NewCommand(customerId, operationType, amount));
  }

  private static async Task CleanupAsync(Guid customerId)
  {
    await using var db = CreateDbContext();

    var operations = await db.Operations
        .Where(x => x.CustomerId == customerId)
        .ToListAsync();

    var operationIds = operations
        .Select(x => x.Id)
        .ToArray();

    if (operationIds.Length > 0)
    {
      var outboxMessages = await db.OutboxMessages
          .Where(x =>
              x.AggregateId.HasValue &&
              operationIds.Contains(x.AggregateId.Value))
          .ToListAsync();

      var ledgerEntries = await db.LedgerEntries
          .Where(x =>
              x.OperationId.HasValue &&
              operationIds.Contains(x.OperationId.Value))
          .ToListAsync();

      db.OutboxMessages.RemoveRange(outboxMessages);
      db.LedgerEntries.RemoveRange(ledgerEntries);
      db.Operations.RemoveRange(operations);
    }

    var customer = await db.Customers
        .FirstOrDefaultAsync(x => x.Id == customerId);

    if (customer is not null)
    {
      db.Customers.Remove(customer);
    }

    await db.SaveChangesAsync();
  }

  [Fact]
  public async Task GetAllAsync_Must_filter_by_customer_and_operation_type()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation);

      await CreateOperationAsync(
          customerId,
          OperationType.VehicleConsultation);

      await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation);

      await using var db = CreateDbContext();

      var repository = new OperationRepository(db, System.TimeProvider.System);

      var result = await repository.GetAllAsync(
          customerId,
          OperationType.PlateConsultation.ToString(),
          null,
          null,
          1,
          50);

      Assert.Equal(2, result.TotalCount);

      Assert.All(
          result.Items,
          item => Assert.Equal(
              OperationType.PlateConsultation.ToString(),
              item.OperationType));
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetAllAsync_Must_filter_by_status()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation);

      await CreateOperationAsync(
          customerId,
          OperationType.VehicleConsultation);

      await using var db = CreateDbContext();

      var repository = new OperationRepository(db, System.TimeProvider.System);

      var result = await repository.GetAllAsync(
          customerId,
          null,
          null,
          null,
          1,
          50,
          status: OperationStatus.Charged.ToString());

      Assert.Equal(2, result.TotalCount);

      Assert.All(
          result.Items,
          item => Assert.Equal(
              OperationStatus.Charged.ToString(),
              item.Status));
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetAllAsync_Must_filter_by_date_range()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      var startDate = DateTimeOffset.UtcNow.AddMinutes(-1);

      await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation);

      await CreateOperationAsync(
          customerId,
          OperationType.VehicleConsultation);

      var endDate = DateTimeOffset.UtcNow.AddMinutes(1);

      await using var db = CreateDbContext();

      var repository = new OperationRepository(db, System.TimeProvider.System);

      var result = await repository.GetAllAsync(
          customerId,
          null,
          startDate,
          endDate,
          1,
          50);

      Assert.Equal(2, result.TotalCount);

      Assert.All(
          result.Items,
          item =>
          {
            Assert.True(item.CreatedAt >= startDate);
            Assert.True(item.CreatedAt <= endDate);
          });
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetAllAsync_Must_return_correct_pagination_metadata()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      for (var i = 0; i < 5; i++)
      {
        await CreateOperationAsync(
            customerId,
            OperationType.PlateConsultation);
      }

      await using var db = CreateDbContext();

      var repository = new OperationRepository(db, System.TimeProvider.System);

      var firstPage = await repository.GetAllAsync(
          customerId,
          null,
          null,
          null,
          1,
          2);

      var secondPage = await repository.GetAllAsync(
          customerId,
          null,
          null,
          null,
          2,
          2);

      var lastPage = await repository.GetAllAsync(
          customerId,
          null,
          null,
          null,
          3,
          2);

      Assert.Equal(5, firstPage.TotalCount);
      Assert.Equal(3, firstPage.TotalPages);
      Assert.Equal(2, firstPage.Items.Count);
      Assert.True(firstPage.HasNextPage);
      Assert.False(firstPage.HasPreviousPage);

      Assert.Equal(2, secondPage.Page);
      Assert.Equal(2, secondPage.Items.Count);
      Assert.True(secondPage.HasNextPage);
      Assert.True(secondPage.HasPreviousPage);

      Assert.Equal(3, lastPage.Page);
      Assert.Single(lastPage.Items);
      Assert.False(lastPage.HasNextPage);
      Assert.True(lastPage.HasPreviousPage);
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetAllAsync_Must_return_empty_page_when_no_operations_match()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation);

      await using var db = CreateDbContext();

      var repository = new OperationRepository(db, System.TimeProvider.System);

      var result = await repository.GetAllAsync(
          customerId,
          OperationType.CrlveIssuance.ToString(),
          null,
          null,
          1,
          50);

      Assert.Empty(result.Items);
      Assert.Equal(0, result.TotalCount);
      Assert.Equal(0, result.TotalPages);
      Assert.False(result.HasNextPage);
      Assert.False(result.HasPreviousPage);
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetAllAsync_Must_return_operations_in_descending_creation_order()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      var createdOperations = new List<OperationDto>();

      for (var i = 0; i < 5; i++)
      {
        var operation = await CreateOperationAsync(
            customerId,
            OperationType.PlateConsultation);

        createdOperations.Add(operation);
      }

      var baseDate = new DateTimeOffset(
          2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

      var datesById = new Dictionary<Guid, DateTimeOffset>
      {
        [createdOperations[0].Id] = baseDate,
        [createdOperations[1].Id] = baseDate.AddMinutes(2),
        [createdOperations[2].Id] = baseDate.AddMinutes(2),
        [createdOperations[3].Id] = baseDate.AddMinutes(1),
        [createdOperations[4].Id] = baseDate
      };

      await using (var updateDb = CreateDbContext())
      {
        foreach (var item in createdOperations)
        {
          var createdAt = datesById[item.Id];

          await updateDb.Operations
              .Where(operation => operation.Id == item.Id)
              .ExecuteUpdateAsync(setters =>
                  setters.SetProperty(
                      operation => operation.CreatedAt,
                      createdAt));
        }
      }

      await using var db = CreateDbContext();

      var repository = new OperationRepository(
          db,
          System.TimeProvider.System);

      var result = await repository.GetAllAsync(
          customerId,
          null,
          null,
          null,
          1,
          50);

      var expectedIds = createdOperations
          .OrderByDescending(item => datesById[item.Id])
          .ThenByDescending(item => item.Id)
          .Select(item => item.Id)
          .ToArray();

      var actualIds = result.Items
          .Select(item => item.Id)
          .ToArray();

      Assert.Equal(expectedIds, actualIds);
      Assert.Equal(5, result.TotalCount);
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetByIdAsync_Must_return_operation_with_ledger_entries()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      var created = await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation,
          25.00m);

      await using (var refundDb = CreateDbContext())
      {
        var refundRepository = new OperationRepository(
            refundDb,
            System.TimeProvider.System);

        await refundRepository.RefundAsync(created.Id);
      }

      await using var db = CreateDbContext();

      var repository = new OperationRepository(
          db,
          System.TimeProvider.System);

      var result = await repository.GetByIdAsync(created.Id);

      Assert.NotNull(result);

      Assert.Equal(created.Id, result.Id);
      Assert.Equal(customerId, result.CustomerId);
      Assert.Equal(
          OperationType.PlateConsultation.ToString(),
          result.OperationType);
      Assert.Equal(25.00m, result.Amount);
      Assert.Equal(
          OperationStatus.Refunded.ToString(),
          result.Status);

      Assert.NotNull(result.RefundedAt);

      Assert.Equal(2, result.LedgerEntries.Count);

      Assert.Contains(
          result.LedgerEntries,
          entry =>
              entry.Type == LedgerEntryType.Debit.ToString()
              && entry.Amount == 25.00m);

      Assert.Contains(
          result.LedgerEntries,
          entry =>
              entry.Type == LedgerEntryType.Credit.ToString()
              && entry.Amount == 25.00m);
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }

  [Fact]
  public async Task GetByIdAsync_Must_return_null_when_operation_does_not_exist()
  {
    await using var db = CreateDbContext();

    var repository = new OperationRepository(
        db,
        System.TimeProvider.System);

    var result = await repository.GetByIdAsync(Guid.NewGuid());

    Assert.Null(result);
  }

  [Fact]
  public async Task GetByIdAsync_Must_return_ledger_entries_in_creation_order()
  {
    var customerId = await CreateCustomerAsync();

    try
    {
      var created = await CreateOperationAsync(
          customerId,
          OperationType.PlateConsultation,
          30.00m);

      await using (var refundDb = CreateDbContext())
      {
        var refundRepository = new OperationRepository(
            refundDb,
            System.TimeProvider.System);

        await refundRepository.RefundAsync(created.Id);
      }

      var earlier = new DateTimeOffset(
          2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

      var later = earlier.AddMinutes(1);

      await using (var updateDb = CreateDbContext())
      {
        await updateDb.LedgerEntries
            .Where(entry =>
                entry.OperationId == created.Id &&
                entry.Type == LedgerEntryType.Debit)
            .ExecuteUpdateAsync(setters =>
                setters.SetProperty(
                    entry => entry.CreatedAt,
                    later));

        await updateDb.LedgerEntries
            .Where(entry =>
                entry.OperationId == created.Id &&
                entry.Type == LedgerEntryType.Credit)
            .ExecuteUpdateAsync(setters =>
                setters.SetProperty(
                    entry => entry.CreatedAt,
                    earlier));
      }

      await using var db = CreateDbContext();

      var repository = new OperationRepository(
          db,
          System.TimeProvider.System);

      var result = await repository.GetByIdAsync(created.Id);

      Assert.NotNull(result);
      Assert.Equal(2, result.LedgerEntries.Count);

      Assert.Equal(
          LedgerEntryType.Credit.ToString(),
          result.LedgerEntries[0].Type);

      Assert.Equal(
          LedgerEntryType.Debit.ToString(),
          result.LedgerEntries[1].Type);

      Assert.True(
          result.LedgerEntries[0].CreatedAt <
          result.LedgerEntries[1].CreatedAt);
    }
    finally
    {
      await CleanupAsync(customerId);
    }
  }
}

