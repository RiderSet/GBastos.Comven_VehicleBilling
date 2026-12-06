using Comven_VehicleBilling.Application.Operations;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.IntegrationTests.Persistence;

[Collection("PostgreSQL integration tests")]
public sealed class OperationIdempotencyTests
{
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

    private static async Task<Guid> CreateCustomerAsync(
        CustomerPlan plan = CustomerPlan.Prepaid,
        decimal initialBalance = 120.01m)
    {
        var customerId = Guid.NewGuid();

        var customer = new Customer(
            customerId,
            $"Idempotency Test {customerId:N}",
            plan,
            Money.Of(initialBalance),
            DateTimeOffset.UtcNow);

        await using var db = CreateDbContext();
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        return customerId;
    }
    private static CreateOperationCommand NewCommand(
        Guid externalId,
        Guid customerId,
        decimal amount = 70.01m)
    {
        return new CreateOperationCommand(
            externalId,
            customerId,
            OperationType.PlateConsultation.ToString(),
            amount);
    }

  private async Task CleanupAsync(Guid externalId, Guid customerId)
  {
    await using var db = CreateDbContext();

    // Localiza todas as operaÃ§Ãµes do cliente associadas
    // ao identificador externo informado.
    var operations = await db.Operations
        .Where(operation =>
            operation.ExternalOperationId == externalId &&
            operation.CustomerId == customerId)
        .ToListAsync();

    var operationIds = operations
        .Select(operation => operation.Id)
        .ToList();

    var outboxMessages = await db.OutboxMessages
        .Where(message =>
            message.AggregateId.HasValue &&
            operationIds.Contains(message.AggregateId.Value))
        .ToListAsync();

    db.OutboxMessages.RemoveRange(outboxMessages);

    var ledgerEntries = await db.LedgerEntries
        .Where(entry =>
            entry.OperationId.HasValue &&
            operationIds.Contains(entry.OperationId.Value))
        .ToListAsync();

    db.LedgerEntries.RemoveRange(ledgerEntries);
    db.Operations.RemoveRange(operations);

    await db.SaveChangesAsync();

    // SÃ³ remove o cliente quando nÃ£o houver outras operaÃ§Ãµes
    // vinculadas a ele.
    var customer = await db.Customers
        .SingleOrDefaultAsync(item => item.Id == customerId);

    if (customer is not null)
    {
      var hasOperations = await db.Operations
          .AnyAsync(operation => operation.CustomerId == customerId);

      if (!hasOperations)
      {
        db.Customers.Remove(customer);
        await db.SaveChangesAsync();
      }
    }
  }
  [Fact]
    public async Task Repeated_operation_with_same_external_id_must_not_duplicate()
    {
        var customerId = await CreateCustomerAsync();
        var externalId = Guid.NewGuid();

        try
        {
            var command = NewCommand(externalId, customerId);

            OperationDto first;
            await using (var db = CreateDbContext())
            {
                first = await new OperationRepository(db, System.TimeProvider.System)
                    .CreateAsync(command);
            }

            OperationDto second;
            await using (var db = CreateDbContext())
            {
                second = await new OperationRepository(db, System.TimeProvider.System)
                    .CreateAsync(command);
            }

            Assert.Equal(first.Id, second.Id);

            await using var verifyDb = CreateDbContext();

            Assert.Equal(
                1,
                await verifyDb.Operations.CountAsync(
                    x => x.ExternalOperationId == externalId));
        }
        finally
        {
            await CleanupAsync(externalId, customerId);
        }
    }

    [Fact]
    public async Task Reusing_external_id_with_different_amount_must_be_rejected()
    {
        var customerId = await CreateCustomerAsync();
        var externalId = Guid.NewGuid();

        try
        {
            await using (var db = CreateDbContext())
            {
                await new OperationRepository(db, System.TimeProvider.System).CreateAsync(
                    NewCommand(externalId, customerId, 70.01m));
            }

            await using (var db = CreateDbContext())
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => new OperationRepository(db, System.TimeProvider.System).CreateAsync(
                        NewCommand(externalId, customerId, 60.01m)));
            }

            await using var verifyDb = CreateDbContext();

            var operations = await verifyDb.Operations
                .Where(x => x.ExternalOperationId == externalId)
                .ToListAsync();

            Assert.Single(operations);
            Assert.Equal(70.01m, operations[0].Amount.Amount);
        }
        finally
        {
            await CleanupAsync(externalId, customerId);
        }
    }

    [Fact]
    public async Task Twenty_concurrent_requests_must_charge_only_once()
    {
        const int requestCount = 20;
        const decimal operationAmount = 70.01m;
        const decimal expectedBalance = 50.00m;

        var customerId = await CreateCustomerAsync();
        var externalId = Guid.NewGuid();

        try
        {
            var command = NewCommand(
                externalId,
                customerId,
                operationAmount);

            var start = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var tasks = Enumerable.Range(0, requestCount)
                .Select(async _ =>
                {
                    await start.Task;

                    await using var db = CreateDbContext();

                    return await new OperationRepository(db, System.TimeProvider.System)
                        .CreateAsync(command);
                })
                .ToArray();

            start.SetResult(true);

            var results = await Task.WhenAll(tasks);

            Assert.Equal(requestCount, results.Length);

            var operationId = results[0].Id;

            Assert.All(
                results,
                result => Assert.Equal(operationId, result.Id));

            await using var verifyDb = CreateDbContext();

            var operations = await verifyDb.Operations
                .Where(x => x.ExternalOperationId == externalId)
                .ToListAsync();

            Assert.Single(operations);
            Assert.Equal(operationAmount, operations[0].Amount.Amount);

            var ledgerEntries = await verifyDb.LedgerEntries
                .Where(x => x.OperationId == operationId)
                .ToListAsync();

            Assert.Single(ledgerEntries);
            Assert.Equal(operationAmount, ledgerEntries[0].Amount.Amount);
            Assert.Equal(LedgerEntryType.Debit, ledgerEntries[0].Type);

            var customer = await verifyDb.Customers
                .AsNoTracking()
                .SingleAsync(x => x.Id == customerId);

            Assert.Equal(expectedBalance, customer.Balance.Amount);
        }
        finally
        {
            await CleanupAsync(externalId, customerId);
        }
    }

  [Fact]
  public async Task Twenty_concurrent_refund_requests_must_credit_only_once()
  {
    const int requestCount = 20;
    const decimal initialBalance = 120.01m;
    const decimal operationAmount = 70.01m;
    const decimal balanceAfterCharge = 50.00m;

    var customerId = await CreateCustomerAsync(
        CustomerPlan.Prepaid,
        initialBalance);

    var externalId = Guid.NewGuid();

    try
    {
      // Primeiro cria uma operação efetivamente cobrada.
      OperationDto createdOperation;

      await using (var db = CreateDbContext())
      {
        createdOperation = await new OperationRepository(db, System.TimeProvider.System)
            .CreateAsync(
                NewCommand(
                    externalId,
                    customerId,
                    operationAmount));
      }

      Assert.Equal("Charged", createdOperation.Status);

      // Confirma o saldo antes de iniciar os estornos.
      await using (var db = CreateDbContext())
      {
        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(x => x.Id == customerId);

        Assert.Equal(balanceAfterCharge, customer.Balance.Amount);
      }

      // Sincroniza as vinte chamadas para iniciar em conjunto.
      var start = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);

      var tasks = Enumerable.Range(0, requestCount)
          .Select(async _ =>
          {
            await start.Task;

            await using var db = CreateDbContext();

            return await new OperationRepository(db, System.TimeProvider.System)
                      .RefundAsync(createdOperation.Id);
          })
          .ToArray();

      start.SetResult(true);

      var results = await Task.WhenAll(tasks);

      Assert.Equal(requestCount, results.Length);

      // Todas as chamadas devem retornar a mesma operação.
      Assert.All(
          results,
          result =>
          {
            Assert.Equal(
                      createdOperation.Id,
                      result.Operation.Id);

            Assert.Equal(
                      "Refunded",
                      result.Operation.Status);
          });

      // Exatamente uma chamada realizou o estorno.
      Assert.Single(
          results,
          result => !result.AlreadyRefunded);

      // As outras chamadas reconheceram o estorno existente.
      Assert.Equal(
          requestCount - 1,
          results.Count(result => result.AlreadyRefunded));

      await using var verifyDb = CreateDbContext();

      // Verifica a operação persistida.
      var operation = await verifyDb.Operations
          .AsNoTracking()
          .SingleAsync(x => x.Id == createdOperation.Id);

      Assert.Equal(OperationStatus.Refunded, operation.Status);
      Assert.Equal(operationAmount, operation.Amount.Amount);

      // Verifica o saldo final.
      var finalCustomer = await verifyDb.Customers
          .AsNoTracking()
          .SingleAsync(x => x.Id == customerId);

      Assert.Equal(initialBalance, finalCustomer.Balance.Amount);

      // Deve existir um débito original e somente um crédito de estorno.
      var ledgerEntries = await verifyDb.LedgerEntries
          .AsNoTracking()
          .Where(x => x.OperationId == createdOperation.Id)
          .ToListAsync();

      Assert.Equal(2, ledgerEntries.Count);

      var debitEntries = ledgerEntries
          .Where(x => x.Type == LedgerEntryType.Debit)
          .ToList();

      var refundEntries = ledgerEntries
          .Where(x => x.Type == LedgerEntryType.Credit)
          .ToList();

      var debitEntry = Assert.Single(debitEntries);
      var refundEntry = Assert.Single(refundEntries);

      Assert.Equal(operationAmount, debitEntry.Amount.Amount);
      Assert.Equal(operationAmount, refundEntry.Amount.Amount);

      // Deve existir somente um evento de estorno na Outbox.
      var refundMessages = await verifyDb.OutboxMessages
          .AsNoTracking()
          .Where(x =>
              x.AggregateId == createdOperation.Id &&
              x.MessageType == "OperationRefunded.v1")
          .ToListAsync();

      Assert.Single(refundMessages);
    }
    finally
    {
      await CleanupAsync(externalId, customerId);
    }
  }

  [Fact]
  public async Task Concurrent_different_operations_must_not_overdraw_balance()
  {
    const decimal operationAmount = 70.01m;
    const decimal expectedBalance = 50.00m;

    var customerId = await CreateCustomerAsync();
    var externalIdA = Guid.NewGuid();
    var externalIdB = Guid.NewGuid();

    try
    {
      var start = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);

      async Task<bool> TryCreateAsync(Guid externalId)
      {
        await start.Task;

        await using var db = CreateDbContext();

        try
        {
          await new OperationRepository(db, System.TimeProvider.System).CreateAsync(
              NewCommand(externalId, customerId, operationAmount));

          return true;
        }
        catch (InvalidOperationException exception)
            when (exception.Message.Contains(
                "Saldo insuficiente",
                StringComparison.OrdinalIgnoreCase))
        {
          return false;
        }
      }

      var taskA = TryCreateAsync(externalIdA);
      var taskB = TryCreateAsync(externalIdB);

      start.SetResult(true);

      var results = await Task.WhenAll(taskA, taskB);

      Assert.Equal(1, results.Count(accepted => accepted));
      Assert.Equal(1, results.Count(accepted => !accepted));

      await using var verifyDb = CreateDbContext();

      var operations = await verifyDb.Operations
          .Where(x =>
              x.ExternalOperationId == externalIdA ||
              x.ExternalOperationId == externalIdB)
          .ToListAsync();

      var operation = Assert.Single(operations);

      Assert.Equal(operationAmount, operation.Amount.Amount);

      var ledgerEntries = await verifyDb.LedgerEntries
          .Where(x => x.OperationId == operation.Id)
          .ToListAsync();

      var ledgerEntry = Assert.Single(ledgerEntries);

      Assert.Equal(operationAmount, ledgerEntry.Amount.Amount);
      Assert.Equal(LedgerEntryType.Debit, ledgerEntry.Type);

      var customer = await verifyDb.Customers
          .AsNoTracking()
          .SingleAsync(x => x.Id == customerId);

      Assert.Equal(expectedBalance, customer.Balance.Amount);
      Assert.True(customer.Balance.Amount >= 0);
    }
    finally
    {
      await CleanupAsync(externalIdA, customerId);
      await CleanupAsync(externalIdB, customerId);
    }
  }

  [Fact]
  public async Task Concurrent_same_external_id_for_different_customers_must_be_rejected()
  {
    const decimal operationAmount = 70.01m;

    var customerA = await CreateCustomerAsync();
    var customerB = await CreateCustomerAsync();
    var externalId = Guid.NewGuid();

    try
    {
      var start = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);

      async Task<OperationDto?> TryCreateAsync(Guid customerId)
      {
        await start.Task;

        await using var db = CreateDbContext();

        try
        {
          return await new OperationRepository(db, System.TimeProvider.System).CreateAsync(
              NewCommand(externalId, customerId, operationAmount));
        }
        catch (InvalidOperationException)
        {
          return null;
        }
      }

      var taskA = TryCreateAsync(customerA);
      var taskB = TryCreateAsync(customerB);

      start.SetResult(true);

      var results = await Task.WhenAll(taskA, taskB);

      var successfulOperation = Assert.Single(
          results,
          result => result is not null)!;

      Assert.Equal(externalId, successfulOperation.ExternalOperationId);

      await using var verifyDb = CreateDbContext();

      var operations = await verifyDb.Operations
          .Where(x => x.ExternalOperationId == externalId)
          .ToListAsync();

      var operation = Assert.Single(operations);

      Assert.Equal(successfulOperation.Id, operation.Id);

      var ledgerEntries = await verifyDb.LedgerEntries
          .Where(x => x.OperationId == operation.Id)
          .ToListAsync();

      Assert.Single(ledgerEntries);

      var winningCustomer = await verifyDb.Customers
          .AsNoTracking()
          .SingleAsync(x => x.Id == operation.CustomerId);

      var losingCustomerId = operation.CustomerId == customerA
          ? customerB
          : customerA;

      var losingCustomer = await verifyDb.Customers
          .AsNoTracking()
          .SingleAsync(x => x.Id == losingCustomerId);

      Assert.Equal(50.00m, winningCustomer.Balance.Amount);
      Assert.Equal(120.01m, losingCustomer.Balance.Amount);
    }
    finally
    {
      await CleanupAsync(externalId, customerA);
      await CleanupAsync(externalId, customerB);
    }
  }

  [Fact]
  public async Task Insufficient_balance_must_not_create_operation_or_debit_ledger()
  {
    const decimal initialBalance = 120.01m;
    const decimal operationAmount = 150.00m;

    var customerId = await CreateCustomerAsync();
    var externalId = Guid.NewGuid();

    try
    {
      await using (var db = CreateDbContext())
      {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new OperationRepository(db, System.TimeProvider.System).CreateAsync(
                NewCommand(externalId, customerId, operationAmount)));
      }

      await using var verifyDb = CreateDbContext();

      var customer = await verifyDb.Customers
          .AsNoTracking()
          .SingleAsync(x => x.Id == customerId);

      Assert.Equal(initialBalance, customer.Balance.Amount);

      var operations = await verifyDb.Operations
          .Where(x => x.ExternalOperationId == externalId)
          .ToListAsync();

      Assert.Empty(operations);

      var operationIds = operations.Select(x => x.Id).ToArray();

      Assert.Equal(
          0,
          await verifyDb.LedgerEntries.CountAsync(
              x => x.OperationId.HasValue &&
                   operationIds.Contains(x.OperationId.Value)));

      Assert.Equal(
          0,
          await verifyDb.OutboxMessages.CountAsync(
              x => x.AggregateId.HasValue &&
                   operationIds.Contains(x.AggregateId.Value)));
    }
    finally
    {
      await CleanupAsync(externalId, customerId);
    }
  }


    [Fact]
    public async Task Prepaid_operation_must_debit_balance_and_create_ledger_and_outbox()
    {
        const decimal initialBalance = 120.01m;
        const decimal operationAmount = 12.50m;
        const decimal expectedBalance = 107.51m;

        var customerId = await CreateCustomerAsync(
            CustomerPlan.Prepaid,
            initialBalance);

        var externalId = Guid.NewGuid();

        try
        {
            OperationDto result;

            await using (var db = CreateDbContext())
            {
                result = await new OperationRepository(db, System.TimeProvider.System).CreateAsync(
                    NewCommand(externalId, customerId, operationAmount));
            }

            Assert.Equal("Charged", result.Status);
            Assert.Equal(operationAmount, result.Amount);

            await using var verifyDb = CreateDbContext();

            var customer = await verifyDb.Customers
                .AsNoTracking()
                .SingleAsync(x => x.Id == customerId);

            Assert.Equal(expectedBalance, customer.Balance.Amount);

            var operation = await verifyDb.Operations
                .SingleAsync(x => x.Id == result.Id);

            Assert.Equal(OperationStatus.Charged, operation.Status);

            var ledgerEntries = await verifyDb.LedgerEntries
                .Where(x => x.OperationId == result.Id)
                .ToListAsync();

            var ledgerEntry = Assert.Single(ledgerEntries);

            Assert.Equal(LedgerEntryType.Debit, ledgerEntry.Type);
            Assert.Equal(operationAmount, ledgerEntry.Amount.Amount);

            var outboxMessages = await verifyDb.OutboxMessages
                .Where(x => x.AggregateId == result.Id)
                .ToListAsync();

            var outboxMessage = Assert.Single(outboxMessages);

            Assert.Equal("OperationCreated.v1", outboxMessage.MessageType);
        }
        finally
        {
            await CleanupAsync(externalId, customerId);
        }
    }

    [Fact]
    public async Task Postpaid_operation_must_not_debit_balance_or_create_ledger()
    {
        const decimal initialBalance = 0m;
        const decimal operationAmount = 12.50m;

        var customerId = await CreateCustomerAsync(
            CustomerPlan.Postpaid,
            initialBalance);

        var externalId = Guid.NewGuid();

        try
        {
            OperationDto result;

            await using (var db = CreateDbContext())
            {
                result = await new OperationRepository(db, System.TimeProvider.System).CreateAsync(
                    NewCommand(externalId, customerId, operationAmount));
            }

            Assert.Equal("AwaitingInvoice", result.Status);
            Assert.Equal(operationAmount, result.Amount);

            await using var verifyDb = CreateDbContext();

            var customer = await verifyDb.Customers
                .AsNoTracking()
                .SingleAsync(x => x.Id == customerId);

            Assert.Equal(initialBalance, customer.Balance.Amount);

            var operation = await verifyDb.Operations
                .SingleAsync(x => x.Id == result.Id);

            Assert.Equal(OperationStatus.AwaitingInvoice, operation.Status);

            var ledgerEntries = await verifyDb.LedgerEntries
                .Where(x => x.OperationId == result.Id)
                .ToListAsync();

            Assert.Empty(ledgerEntries);

            var outboxMessages = await verifyDb.OutboxMessages
                .Where(x => x.AggregateId == result.Id)
                .ToListAsync();

            var outboxMessage = Assert.Single(outboxMessages);

            Assert.Equal("OperationCreated.v1", outboxMessage.MessageType);
        }
        finally
        {
            await CleanupAsync(externalId, customerId);
        }
    }
}





