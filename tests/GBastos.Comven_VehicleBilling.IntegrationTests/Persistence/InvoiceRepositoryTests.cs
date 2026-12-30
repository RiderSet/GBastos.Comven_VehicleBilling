using Comven_VehicleBilling.Application.Abstractions.Payments;
using Comven_VehicleBilling.Application.Invoices;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Comven_VehicleBilling.Infrastructure.PaymentsProvider;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.IntegrationTests.Persistence;

[Collection("PostgreSQL integration tests")]
public sealed class InvoiceRepositoryTests
{
  [Fact]
  public async Task CreateAsync_ShouldInvoiceOnlyOperationsInsideReferenceMonth_AndBeIdempotent()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(
        string.IsNullOrWhiteSpace(connectionString),
        "Configure VEHICLE_BILLING_TEST_CONNECTION_STRING.");

    var connection = new Npgsql.NpgsqlConnectionStringBuilder(
        connectionString);

    Assert.Equal(
        "vehicle_billing_test",
        connection.Database);

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();

    var octoberOperation1 = Guid.NewGuid();
    var octoberOperation2 = Guid.NewGuid();
    var septemberOperation = Guid.NewGuid();
    var novemberOperation = Guid.NewGuid();

    Guid? invoiceId = null;

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      var customer = new Customer(
          customerId,
          $"Invoice Integration Test {customerId:N}",
          CustomerPlan.Postpaid,
          Money.Zero,
          new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));

      db.Customers.Add(customer);

      AddAwaitingInvoiceOperation(
          db, octoberOperation1, customerId,
          OperationType.VehicleConsultation,
          12.50m,
          new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));

      AddAwaitingInvoiceOperation(
          db, octoberOperation2, customerId,
          OperationType.CrlveIssuance,
          45.00m,
          new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero));

      AddAwaitingInvoiceOperation(
          db, septemberOperation, customerId,
          OperationType.PlateConsultation,
          8.90m,
          new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero));

      AddAwaitingInvoiceOperation(
          db, novemberOperation, customerId,
          OperationType.PlateConsultation,
          8.90m,
          new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

      await db.SaveChangesAsync();

      var testClock = new FixedTimeProvider(
          new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

      var repository = new InvoiceRepository(db, testClock);

      var command = new CreateInvoiceCommand(
          customerId,
          new DateOnly(2026, 10, 15));

      var result = await repository.CreateAsync(command);

      invoiceId = result.Id;

      Assert.Equal(customerId, result.CustomerId);
      Assert.Equal(new DateOnly(2026, 10, 1), result.PeriodStart);
      Assert.Equal(new DateOnly(2026, 11, 1), result.PeriodEnd);
      Assert.Equal(57.50m, result.Amount);

      var operations = await db.Operations
          .Where(x => x.CustomerId == customerId)
          .ToDictionaryAsync(x => x.Id);

      Assert.Equal(
          OperationStatus.Invoiced,
          operations[octoberOperation1].Status);

      Assert.Equal(
          OperationStatus.Invoiced,
          operations[octoberOperation2].Status);

      Assert.Equal(
          OperationStatus.AwaitingInvoice,
          operations[septemberOperation].Status);

      Assert.Equal(
          OperationStatus.AwaitingInvoice,
          operations[novemberOperation].Status);

      var invoice = await db.Invoices
          .Include(x => x.Items)
          .SingleAsync(x => x.Id == result.Id);

      Assert.Equal(2, invoice.Items.Count);

      Assert.Contains(
          invoice.Items,
          x => x.OperationId == octoberOperation1);

      Assert.Contains(
          invoice.Items,
          x => x.OperationId == octoberOperation2);

      var secondResult = await repository.CreateAsync(command);

      Assert.Equal(result.Id, secondResult.Id);

      var invoiceCount = await db.Invoices
          .CountAsync(x => x.CustomerId == customerId);

      Assert.Equal(1, invoiceCount);
    }
    finally
    {
      if (invoiceId.HasValue)
      {
        await db.OutboxMessages
            .Where(x => x.AggregateId == invoiceId.Value)
            .ExecuteDeleteAsync();
      }

      await db.InvoiceItems
          .Where(x => x.Invoice.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Operations
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Invoices
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Customers
          .Where(x => x.Id == customerId)
          .ExecuteDeleteAsync();
    }
  }

  [Fact]
  public async Task CreateAsync_ShouldRejectOpenPeriod_AndGenerateInvoiceAfterPeriodCloses()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    Guid? invoiceId = null;

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      db.Customers.Add(new Customer(
          customerId,
          $"November Invoice Test {customerId:N}",
          CustomerPlan.Postpaid,
          Money.Zero,
          new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));

      AddAwaitingInvoiceOperation(
          db,
          operationId,
          customerId,
          OperationType.VehicleConsultation,
          12.50m,
          new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));

      await db.SaveChangesAsync();

      var command = new CreateInvoiceCommand(
          customerId,
          new DateOnly(2026, 11, 23));

      // Novembro ainda estÃƒÂ¡ aberto.
      var openPeriodRepository = new InvoiceRepository(
          db,
          new FixedTimeProvider(
              new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero)));

      var exception = await Assert.ThrowsAsync<InvalidOperationException>(
          () => openPeriodRepository.CreateAsync(command));

      Assert.Equal(
          "O período de faturamento ainda não pode gerar uma fatura.",
          exception.Message);

      // Dezembro comeÃƒÂ§ou: novembro estÃƒÂ¡ fechado.
      var closedPeriodRepository = new InvoiceRepository(
            db,
            new FixedTimeProvider(
                new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));

      var result = await closedPeriodRepository.CreateAsync(command);

      invoiceId = result.Id;

      Assert.Equal(customerId, result.CustomerId);
      Assert.Equal(new DateOnly(2026, 11, 1), result.PeriodStart);
      Assert.Equal(new DateOnly(2026, 12, 1), result.PeriodEnd);
      Assert.Equal(12.50m, result.Amount);
      Assert.Single(result.Items);

      Assert.Equal(operationId, result.Items[0].OperationId);

      var operation = await db.Operations
          .SingleAsync(x => x.Id == operationId);

      Assert.Equal(OperationStatus.Invoiced, operation.Status);
      Assert.Equal(result.Id, operation.InvoiceId);

      var repeatedResult = await closedPeriodRepository.CreateAsync(command);

      Assert.Equal(result.Id, repeatedResult.Id);

      Assert.Equal(
          1,
          await db.Invoices.CountAsync(
              x => x.CustomerId == customerId));

      Assert.Equal(
          1,
          await db.OutboxMessages.CountAsync(
              x => x.AggregateId == result.Id));
    }
    finally
    {
      if (invoiceId.HasValue)
      {
        await db.OutboxMessages
            .Where(x => x.AggregateId == invoiceId.Value)
            .ExecuteDeleteAsync();
      }

      await db.InvoiceItems
          .Where(x => x.Invoice.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Operations
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Invoices
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await db.Customers
          .Where(x => x.Id == customerId)
          .ExecuteDeleteAsync();
    }
  }


  [Fact]
  public async Task StartPaymentAsync_ShouldChangeStatusToProcessing()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var result = await repository.StartPaymentAsync(invoiceId);

      Assert.NotNull(result);
      Assert.Equal("PaymentProcessing", result.Status);

      var persistedInvoice = await db.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(
          InvoiceStatus.PaymentProcessing,
          persistedInvoice.Status);

      var secondAttempt =
          await repository.StartPaymentAsync(invoiceId);

      Assert.Null(secondAttempt);

      Assert.Empty(await db.OutboxMessages
          .Where(x => x.AggregateId == invoiceId)
          .ToListAsync());
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);
    }
  }

  [Theory]
  [InlineData(
      PaymentOutcome.Approved,
      InvoiceStatus.Paid,
      "InvoicePaid.v1")]
  [InlineData(
      PaymentOutcome.Rejected,
      InvoiceStatus.PaymentFailed,
      "InvoicePaymentFailed.v1")]
  [InlineData(
      PaymentOutcome.Unknown,
      InvoiceStatus.PaymentUnknown,
      "InvoicePaymentUnknown.v1")]
  public async Task CompletePaymentAsync_ShouldPersistOutcomeAndOutboxEvent_AndBeIdempotent(
      PaymentOutcome outcome,
      InvoiceStatus expectedStatus,
      string expectedMessageType)
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var started = await repository.StartPaymentAsync(invoiceId);

      Assert.NotNull(started);
      Assert.Equal("PaymentProcessing", started.Status);

      var result = await repository.CompletePaymentAsync(
          invoiceId,
          outcome);

      Assert.Equal(expectedStatus.ToString(), result.Status);

      var persistedInvoice = await db.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(expectedStatus, persistedInvoice.Status);

      var messages = await db.OutboxMessages
          .AsNoTracking()
          .Where(x => x.AggregateId == invoiceId)
          .ToListAsync();

      var message = Assert.Single(messages);

      Assert.Equal(expectedMessageType, message.MessageType);
      Assert.False(string.IsNullOrWhiteSpace(message.Payload));

      // Repetir o mesmo resultado nÃƒÂ£o pode criar outro evento.
      var repeatedResult = await repository.CompletePaymentAsync(
          invoiceId,
          outcome);

      Assert.Equal(expectedStatus.ToString(), repeatedResult.Status);

      var finalMessageCount = await db.OutboxMessages
          .AsNoTracking()
          .CountAsync(x => x.AggregateId == invoiceId);

      Assert.Equal(1, finalMessageCount);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);
    }
  }

  [Theory]
  [InlineData(PaymentOutcome.Approved, PaymentOutcome.Rejected)]
  [InlineData(PaymentOutcome.Rejected, PaymentOutcome.Approved)]
  public async Task CompletePaymentAsync_ShouldRejectConflictingOutcomeAfterFinalization(
      PaymentOutcome initialOutcome,
      PaymentOutcome conflictingOutcome)
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      await repository.StartPaymentAsync(invoiceId);

      await repository.CompletePaymentAsync(
          invoiceId,
          initialOutcome,
          externalPaymentId: "external-payment-original");

      await Assert.ThrowsAsync<InvalidOperationException>(
          () => repository.CompletePaymentAsync(
              invoiceId,
              conflictingOutcome,
              externalPaymentId: "external-payment-conflicting"));

      var persistedInvoice = await db.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      var expectedStatus = initialOutcome == PaymentOutcome.Approved
          ? InvoiceStatus.Paid
          : InvoiceStatus.PaymentFailed;

      Assert.Equal(expectedStatus, persistedInvoice.Status);

      Assert.Equal(
          "external-payment-original",
          persistedInvoice.ExternalPaymentId);

      var messages = await db.OutboxMessages
          .AsNoTracking()
          .Where(x => x.AggregateId == invoiceId)
          .ToListAsync();

      Assert.Single(messages);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);
    }
  }

  [Theory]
  [InlineData(
      PaymentOutcome.Approved,
      InvoiceStatus.Paid,
      "InvoicePaid.v1")]
  [InlineData(
      PaymentOutcome.Rejected,
      InvoiceStatus.PaymentFailed,
      "InvoicePaymentFailed.v1")]
  public async Task CompletePaymentAsync_ShouldReconcileUnknownPaymentAndPersistExternalId(
      PaymentOutcome reconciliationOutcome,
      InvoiceStatus expectedStatus,
      string expectedMessageType)
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    const string externalPaymentId = "external-reconciled-001";

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      // 1. Inicia o pagamento.
      var started = await repository.StartPaymentAsync(invoiceId);

      Assert.NotNull(started);
      Assert.Equal("PaymentProcessing", started.Status);

      // 2. Simula a perda de comunicaÃƒÂ§ÃƒÂ£o com o provedor.
      var unknown = await repository.CompletePaymentAsync(
          invoiceId,
          PaymentOutcome.Unknown);

      Assert.Equal("PaymentUnknown", unknown.Status);

      // 3. Reconcilia o pagamento original.
      // NÃƒÂ£o existe uma nova chamada de cobranÃƒÂ§a nesta etapa.
      var reconciled = await repository.CompletePaymentAsync(
          invoiceId,
          reconciliationOutcome,
          externalPaymentId: externalPaymentId);

      Assert.Equal(expectedStatus.ToString(), reconciled.Status);

      // 4. Confirma a persistÃƒÂªncia no PostgreSQL.
      var persistedInvoice = await db.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(expectedStatus, persistedInvoice.Status);
      Assert.Equal(
          externalPaymentId,
          persistedInvoice.ExternalPaymentId);

      // 5. Confirma os eventos Outbox das duas transiÃƒÂ§ÃƒÂµes.
      var messages = await db.OutboxMessages
          .AsNoTracking()
          .Where(x => x.AggregateId == invoiceId)
          .Select(x => x.MessageType)
          .ToListAsync();


      // 5. Confirma que o identificador externo tambÃƒÂ©m ÃƒÂ© devolvido pelo DTO.
      var invoiceDto = await repository.GetByIdAsync(
          invoiceId,
          CancellationToken.None);

      Assert.NotNull(invoiceDto);
      Assert.Equal(externalPaymentId, invoiceDto.ExternalPaymentId);
      Assert.Equal(2, messages.Count);
      Assert.Contains("InvoicePaymentUnknown.v1", messages);
      Assert.Contains(expectedMessageType, messages);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);
    }
  }

  private static VehicleBillingDbContext CreateDbContext()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(
        string.IsNullOrWhiteSpace(connectionString),
        "Configure VEHICLE_BILLING_TEST_CONNECTION_STRING.");

    var connection =
        new Npgsql.NpgsqlConnectionStringBuilder(connectionString);

    Assert.Equal("vehicle_billing_test", connection.Database);

    var options =
        new DbContextOptionsBuilder<VehicleBillingDbContext>()
            .UseNpgsql(connectionString)
            .Options;

    return new VehicleBillingDbContext(options);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnInvoiceWithItems()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var result = await repository.GetByIdAsync(invoiceId);

      Assert.NotNull(result);
      Assert.Equal(invoiceId, result.Id);
      Assert.Equal(customerId, result.CustomerId);
      Assert.Equal(12.50m, result.Amount);
      Assert.Equal("PaymentPending", result.Status);
      Assert.Single(result.Items);

      Assert.Equal(operationId, result.Items[0].OperationId);
      Assert.Equal(12.50m, result.Items[0].Amount);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);
    }
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnNull_WhenInvoiceDoesNotExist()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    await using var db = new VehicleBillingDbContext(options);

    var repository = new InvoiceRepository(
        db,
        TimeProvider.System);

    var result = await repository.GetByIdAsync(Guid.NewGuid());

    Assert.Null(result);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldThrow_WhenIdIsEmpty()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    await using var db = new VehicleBillingDbContext(options);

    var repository = new InvoiceRepository(
        db,
        TimeProvider.System);

    await Assert.ThrowsAsync<ArgumentException>(
        () => repository.GetByIdAsync(Guid.Empty));
  }

  [Fact]
  public async Task GetAllAsync_ShouldFilterByCustomerAndIncludeItems()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var otherCustomerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();
    var otherInvoiceId = Guid.NewGuid();
    var otherOperationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      await CreatePaymentTestDataAsync(
          db,
          otherCustomerId,
          otherInvoiceId,
          otherOperationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var result = await repository.GetAllAsync(customerId);

      var invoice = Assert.Single(result);

      Assert.Equal(invoiceId, invoice.Id);
      Assert.Equal(customerId, invoice.CustomerId);
      Assert.Single(invoice.Items);
      Assert.Equal(operationId, invoice.Items[0].OperationId);
      Assert.Equal(12.50m, invoice.Amount);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      await CleanupPaymentTestDataAsync(
          db,
          otherCustomerId,
          otherInvoiceId,
          otherOperationId);
    }
  }

  [Fact]
  public async Task GetAllAsync_ShouldReturnInvoicesFromAllCustomers_WhenCustomerFilterIsNotProvided()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();
    var otherCustomerId = Guid.NewGuid();

    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    var otherInvoiceId = Guid.NewGuid();
    var otherOperationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      await CreatePaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      await CreatePaymentTestDataAsync(
          db,
          otherCustomerId,
          otherInvoiceId,
          otherOperationId);

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var result = await repository.GetAllAsync();

      var firstInvoice = Assert.Single(
          result,
          x => x.Id == invoiceId);

      var secondInvoice = Assert.Single(
          result,
          x => x.Id == otherInvoiceId);

      Assert.Equal(customerId, firstInvoice.CustomerId);
      Assert.Equal(12.50m, firstInvoice.Amount);
      Assert.Single(firstInvoice.Items);
      Assert.Equal(operationId, firstInvoice.Items[0].OperationId);

      Assert.Equal(otherCustomerId, secondInvoice.CustomerId);
      Assert.Equal(12.50m, secondInvoice.Amount);
      Assert.Single(secondInvoice.Items);
      Assert.Equal(otherOperationId, secondInvoice.Items[0].OperationId);
    }
    finally
    {
      await CleanupPaymentTestDataAsync(
          db, customerId, invoiceId, operationId);

      await CleanupPaymentTestDataAsync(
          db,
          otherCustomerId,
          otherInvoiceId,
          otherOperationId);
    }
  }

  [Fact]
  public async Task GetAllAsync_ShouldOrderByCreatedAtDescending()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    Assert.False(string.IsNullOrWhiteSpace(connectionString));

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    var customerId = Guid.NewGuid();

    var firstInvoiceId = Guid.NewGuid();
    var firstOperationId = Guid.NewGuid();

    var secondInvoiceId = Guid.NewGuid();
    var secondOperationId = Guid.NewGuid();

    await using var db = new VehicleBillingDbContext(options);

    try
    {
      var customer = new Customer(
          customerId,
          $"Invoice Ordering Test {customerId:N}",
          CustomerPlan.Postpaid,
          Money.Zero,
          new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));

      db.Customers.Add(customer);

      var firstOperation = new Operation(
          firstOperationId,
          Guid.NewGuid(),
          customerId,
          OperationType.VehicleConsultation,
          Money.Of(12.50m),
          Guid.NewGuid().ToString("N"),
          new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));

      firstOperation.MarkAwaitingInvoice();

      var secondOperation = new Operation(
          secondOperationId,
          Guid.NewGuid(),
          customerId,
          OperationType.VehicleConsultation,
          Money.Of(20.00m),
          Guid.NewGuid().ToString("N"),
          new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));

      secondOperation.MarkAwaitingInvoice();

      db.Operations.AddRange(firstOperation, secondOperation);

      var firstInvoice = new Invoice(
          firstInvoiceId,
          customerId,
          new DateOnly(2026, 10, 1),
          new DateOnly(2026, 11, 1),
          new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

      firstInvoice.AddItem(
          new InvoiceItem(
              firstInvoiceId,
              firstOperationId,
              Money.Of(12.50m)));

      firstInvoice.FinalizeInvoice();

      var secondInvoice = new Invoice(
          secondInvoiceId,
          customerId,
          new DateOnly(2026, 11, 1),
          new DateOnly(2026, 12, 1),
          new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

      secondInvoice.AddItem(
          new InvoiceItem(
              secondInvoiceId,
              secondOperationId,
              Money.Of(20.00m)));

      secondInvoice.FinalizeInvoice();

      db.Invoices.AddRange(firstInvoice, secondInvoice);

      await db.SaveChangesAsync();

      var repository = new InvoiceRepository(
          db,
          TimeProvider.System);

      var result = await repository.GetAllAsync(customerId);

      Assert.Equal(2, result.Count);

      Assert.Equal(secondInvoiceId, result[0].Id);
      Assert.Equal(20.00m, result[0].Amount);
      Assert.Single(result[0].Items);
      Assert.Equal(secondOperationId, result[0].Items[0].OperationId);

      Assert.Equal(firstInvoiceId, result[1].Id);
      Assert.Equal(12.50m, result[1].Amount);
      Assert.Single(result[1].Items);
      Assert.Equal(firstOperationId, result[1].Items[0].OperationId);
    }
    finally
    {
      await db.OutboxMessages
          .Where(x =>
              x.AggregateId == firstInvoiceId ||
              x.AggregateId == secondInvoiceId)
          .ExecuteDeleteAsync();

      await db.InvoiceItems
          .Where(x =>
              x.InvoiceId == firstInvoiceId ||
              x.InvoiceId == secondInvoiceId)
          .ExecuteDeleteAsync();

      await db.Invoices
          .Where(x =>
              x.Id == firstInvoiceId ||
              x.Id == secondInvoiceId)
          .ExecuteDeleteAsync();

      await db.Operations
          .Where(x =>
              x.Id == firstOperationId ||
              x.Id == secondOperationId)
          .ExecuteDeleteAsync();

      await db.Customers
          .Where(x => x.Id == customerId)
          .ExecuteDeleteAsync();
    }
  }

  private static async Task CreatePaymentTestDataAsync(
        VehicleBillingDbContext db,
        Guid customerId,
        Guid invoiceId,
        Guid operationId)
  {
    var customer = new Customer(
        customerId,
        $"Payment Integration Test {customerId:N}",
        CustomerPlan.Postpaid,
        Money.Zero,
        new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));

    db.Customers.Add(customer);

    var operation = new Operation(
        operationId,
        Guid.NewGuid(),
        customerId,
        OperationType.VehicleConsultation,
        Money.Of(12.50m),
        Guid.NewGuid().ToString("N"),
        new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero));

    operation.MarkAwaitingInvoice();

    db.Operations.Add(operation);

    var invoice = new Invoice(
        invoiceId,
        customerId,
        new DateOnly(2026, 10, 1),
        new DateOnly(2026, 11, 1),
        new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

    invoice.AddItem(
        new InvoiceItem(
            invoiceId,
            operationId,
            Money.Of(12.50m)));

    invoice.FinalizeInvoice();

    db.Invoices.Add(invoice);

    await db.SaveChangesAsync();
  }

  private static async Task CleanupPaymentTestDataAsync(
      VehicleBillingDbContext db,
      Guid customerId,
      Guid invoiceId,
      Guid operationId)
  {
    await db.OutboxMessages
        .Where(x => x.AggregateId == invoiceId)
        .ExecuteDeleteAsync();

    await db.InvoiceItems
        .Where(x => x.InvoiceId == invoiceId)
        .ExecuteDeleteAsync();

    await db.Invoices
        .Where(x => x.Id == invoiceId)
        .ExecuteDeleteAsync();

    await db.Operations
        .Where(x => x.Id == operationId)
        .ExecuteDeleteAsync();

    await db.Customers
        .Where(x => x.Id == customerId)
        .ExecuteDeleteAsync();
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

  private sealed class MutableTimeProvider : TimeProvider
  {
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset utcNow)
    {
      _utcNow = utcNow;
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan duration)
    {
      _utcNow = _utcNow.Add(duration);
    }
  }

  private static void AddAwaitingInvoiceOperation(
      VehicleBillingDbContext db,
      Guid operationId,
      Guid customerId,
      OperationType type,
      decimal amount,
      DateTimeOffset createdAt)
  {
    var operation = new Operation(
        operationId,
        Guid.NewGuid(),
        customerId,
        type,
        Money.Of(amount),
        Guid.NewGuid().ToString("N"),
        createdAt);

    operation.MarkAwaitingInvoice();

    db.Operations.Add(operation);
  }

  [Fact]
  public async Task CreateAsync_ShouldGenerateOnlyOneInvoice_WhenRequestsAreConcurrent()
  {
    const int requestCount = 20;

    var customerId = Guid.NewGuid();
    var operation1Id = Guid.NewGuid();
    var operation2Id = Guid.NewGuid();

    var command = new CreateInvoiceCommand(
        customerId,
        new DateOnly(2026, 11, 23));

    var testClock = new FixedTimeProvider(
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    try
    {
      // 1. Prepara o cliente e as operações.
      await using (var setupDb = CreateDbContext())
      {
        setupDb.Customers.Add(new Customer(
            customerId,
            $"Concurrent Invoice Test {customerId:N}",
            CustomerPlan.Postpaid,
            Money.Zero,
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));

        AddAwaitingInvoiceOperation(
            setupDb,
            operation1Id,
            customerId,
            OperationType.VehicleConsultation,
            12.50m,
            new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));

        AddAwaitingInvoiceOperation(
            setupDb,
            operation2Id,
            customerId,
            OperationType.CrlveIssuance,
            45.00m,
            new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));

        await setupDb.SaveChangesAsync();
      }

      // 2. Libera as 20 requisições simultaneamente.
      var start = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);

      var tasks = Enumerable.Range(0, requestCount)
          .Select(async _ =>
          {
            await start.Task;

            await using var db = CreateDbContext();

            var repository = new InvoiceRepository(db, testClock);

            return await repository.CreateAsync(command);
          })
          .ToArray();

      start.SetResult(true);

      var results = await Task.WhenAll(tasks);

      // 3. Todas as requisições devem retornar a mesma fatura.
      Assert.Equal(requestCount, results.Length);

      var invoiceId = results[0].Id;

      Assert.All(
          results,
          result => Assert.Equal(invoiceId, result.Id));

      Assert.All(
          results,
          result => Assert.Equal(57.50m, result.Amount));

      // 4. Confirma o estado persistido no PostgreSQL.
      await using var verificationDb = CreateDbContext();

      var invoices = await verificationDb.Invoices
          .AsNoTracking()
          .Where(x =>
              x.CustomerId == customerId &&
              x.PeriodStart == new DateOnly(2026, 11, 1) &&
              x.PeriodEnd == new DateOnly(2026, 12, 1) &&
              x.OriginalInvoiceId == null)
          .ToListAsync();

      var invoice = Assert.Single(invoices);

      Assert.Equal(invoiceId, invoice.Id);

      Assert.Equal(
          2,
          await verificationDb.InvoiceItems.CountAsync(
              x => x.InvoiceId == invoiceId));

      var operations = await verificationDb.Operations
          .AsNoTracking()
          .Where(x => x.CustomerId == customerId)
          .ToListAsync();

      Assert.Equal(2, operations.Count);

      Assert.All(
          operations,
          operation =>
          {
            Assert.Equal(OperationStatus.Invoiced, operation.Status);
            Assert.Equal(invoiceId, operation.InvoiceId);
          });

      // 5. Deve existir somente um evento InvoiceCreated.v1.
      var invoiceCreatedEvents = await verificationDb.OutboxMessages
          .CountAsync(x =>
              x.AggregateId == invoiceId &&
              x.MessageType == "InvoiceCreated.v1");

      Assert.Equal(1, invoiceCreatedEvents);
    }
    finally
    {
      // 6. Limpeza mesmo se alguma asserção ou requisição falhar.
      await using var cleanupDb = CreateDbContext();

      var invoiceIds = await cleanupDb.Invoices
          .Where(x => x.CustomerId == customerId)
          .Select(x => x.Id)
          .ToListAsync();

      if (invoiceIds.Count > 0)
      {
        await cleanupDb.OutboxMessages
            .Where(x =>
                x.AggregateId.HasValue &&
                invoiceIds.Contains(x.AggregateId.Value))
            .ExecuteDeleteAsync();
      }

      await cleanupDb.InvoiceItems
          .Where(x => x.Invoice.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await cleanupDb.Operations
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await cleanupDb.Invoices
          .Where(x => x.CustomerId == customerId)
          .ExecuteDeleteAsync();

      await cleanupDb.Customers
          .Where(x => x.Id == customerId)
          .ExecuteDeleteAsync();
    }
  }

  [Fact]
  public async Task PayAsync_ShouldReconcileUnknownPayment_AfterProviderRecreation()
  {
    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using (var setupDb = CreateDbContext())
    {
      await CreatePaymentTestDataAsync(
          setupDb,
          customerId,
          invoiceId,
          operationId);
    }

    try
    {
      var request = new PaymentRequest(
          invoiceId,
          customerId,
          12.50m,
          invoiceId.ToString("N"));

      // 1. Primeira instância: registra a cobrança aprovada.
      var firstProvider = new PaymentProvider(
          new InvoiceTestDbContextFactory());

      var originalPayment =
          await firstProvider.ProcessPaymentAsync(request);

      Assert.Equal(
          PaymentOutcome.Approved,
          originalPayment.Outcome);

      // 2. Simula a perda da resposta após a cobrança.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(
            db,
            TimeProvider.System);

        var started = await repository.StartPaymentAsync(invoiceId);

        Assert.NotNull(started);

        var unknown = await repository.CompletePaymentAsync(
            invoiceId,
            PaymentOutcome.Unknown);

        Assert.Equal("PaymentUnknown", unknown.Status);
      }

      // 3. Simula a reinicialização do PaymentProvider.
      var restartedProvider = new PaymentProvider(
          new InvoiceTestDbContextFactory());

      // 4. Reconcilia utilizando o serviço real.
      await using (var paymentDb = CreateDbContext())
      {
        var repository = new InvoiceRepository(
            paymentDb,
            TimeProvider.System);

        var claims = await repository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));

        var claim = Assert.Single(claims);

        var service = new InvoicePaymentService(
            repository,
            restartedProvider);

        var result = await service.ReconcileClaimedAsync(
            claim.InvoiceId,
            claim.LockId);

        Assert.Equal("Paid", result.Status);

        Assert.Equal(
            originalPayment.ExternalPaymentId,
            result.ExternalPaymentId);
      }

      // 5. Verifica a persistência definitiva.
      await using var verificationDb = CreateDbContext();

      var persistedInvoice = await verificationDb.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(
          InvoiceStatus.Paid,
          persistedInvoice.Status);

      Assert.Equal(
          originalPayment.ExternalPaymentId,
          persistedInvoice.ExternalPaymentId);

      // 6. Confirma que existe somente uma transação no provider.
      var transactions = await verificationDb.PaymentProviderTransactions
          .AsNoTracking()
          .Where(x => x.InvoiceId == invoiceId)
          .ToListAsync();

      var transaction = Assert.Single(transactions);

      Assert.Equal(PaymentOutcome.Approved, transaction.Outcome);

      Assert.Equal(
          originalPayment.ExternalPaymentId,
          transaction.ExternalPaymentId);

      // 7. Confirma os eventos de desconhecido e aprovado.
      var messages = await verificationDb.OutboxMessages
          .AsNoTracking()
          .Where(x => x.AggregateId == invoiceId)
          .Select(x => x.MessageType)
          .ToListAsync();

      Assert.Equal(2, messages.Count);

      Assert.Contains("InvoicePaymentUnknown.v1", messages);
      Assert.Contains("InvoicePaid.v1", messages);
    }
    finally
    {
      await using var cleanupDb = CreateDbContext();

      await cleanupDb.PaymentProviderTransactions
          .Where(x => x.InvoiceId == invoiceId)
          .ExecuteDeleteAsync();

      await CleanupPaymentTestDataAsync(
          cleanupDb,
          customerId,
          invoiceId,
          operationId);
    }
  }
  [Fact]
  public async Task PayAsync_MustChargeOnlyOnce_WhenTwoRequestsAreConcurrent()
  {
    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    await using (var setupDb = CreateDbContext())
    {
      await CreatePaymentTestDataAsync(
          setupDb,
          customerId,
          invoiceId,
          operationId);
    }

    var provider = new ControlledPaymentProvider();

    try
    {
      await using var firstDb = CreateDbContext();
      await using var secondDb = CreateDbContext();

      var firstService = new InvoicePaymentService(
          new InvoiceRepository(firstDb, TimeProvider.System),
          provider);

      var secondService = new InvoicePaymentService(
          new InvoiceRepository(secondDb, TimeProvider.System),
          provider);

      // A primeira solicitaÃ§Ã£o inicia a cobranÃ§a e fica aguardando
      // a liberaÃ§Ã£o controlada pelo teste.
      var firstTask = firstService.PayAsync(invoiceId);

      await provider.ProcessStarted;

      // A segunda solicitaÃ§Ã£o encontra PaymentProcessing.
      // Deve consultar a cobranÃ§a existente, sem iniciar outra.
      var secondResult = await secondService.PayAsync(invoiceId);

      Assert.Equal("PaymentProcessing", secondResult.Status);
      Assert.Equal(1, provider.ProcessCallCount);
      Assert.Equal(0, provider.LookupCallCount);

      // Libera a primeira solicitaÃ§Ã£o para concluir.
      provider.ReleaseProcess();

      var firstResult = await firstTask;

      Assert.Equal("Paid", firstResult.Status);
      Assert.Equal($"PAY-{invoiceId:N}", firstResult.ExternalPaymentId);

      Assert.Equal(1, provider.ProcessCallCount);
      Assert.Equal(0, provider.LookupCallCount);

      // Confirma o estado definitivo persistido no PostgreSQL.
      await using var verificationDb = CreateDbContext();

      var persistedInvoice = await verificationDb.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(InvoiceStatus.Paid, persistedInvoice.Status);
      Assert.Equal(
          $"PAY-{invoiceId:N}",
          persistedInvoice.ExternalPaymentId);

      // A concorrÃªncia nÃ£o pode gerar dois eventos de pagamento aprovado.
      var paidEvents = await verificationDb.OutboxMessages
          .CountAsync(x =>
              x.AggregateId == invoiceId &&
              x.MessageType == "InvoicePaid.v1");

      Assert.Equal(1, paidEvents);
    }
    finally
    {
      await using var cleanupDb = CreateDbContext();

      await CleanupPaymentTestDataAsync(
          cleanupDb,
          customerId,
          invoiceId,
          operationId);
    }
  }

  [Fact]
  public async Task ClaimInvoicesForReconciliationAsync_ShouldClaimInvoiceOnlyOnce_WhenWorkersRunConcurrently()
  {
    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    var clock = new MutableTimeProvider(
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    try
    {
      // 1. Prepara a fatura no banco de testes.
      await using (var setupDb = CreateDbContext())
      {
        await CreatePaymentTestDataAsync(
            setupDb,
            customerId,
            invoiceId,
            operationId);
      }

      // 2. Coloca a fatura em PaymentUnknown.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var started = await repository.StartPaymentAsync(invoiceId);
        Assert.NotNull(started);

        var result = await repository.CompletePaymentAsync(
            invoiceId,
            PaymentOutcome.Unknown);

        Assert.Equal("PaymentUnknown", result.Status);
      }

      // 3. Cria dois workers com DbContexts independentes.
      await using var firstDb = CreateDbContext();
      await using var secondDb = CreateDbContext();

      var firstRepository = new InvoiceRepository(firstDb, clock);
      var secondRepository = new InvoiceRepository(secondDb, clock);

      // 4. Sincroniza o início das duas tentativas.
      var startGate = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);

      var firstTask = Task.Run(async () =>
      {
        await startGate.Task;

        return await firstRepository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));
      });

      var secondTask = Task.Run(async () =>
      {
        await startGate.Task;

        return await secondRepository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));
      });

      // Libera os dois workers. 
      startGate.SetResult(true);

      var workerResults = await Task.WhenAll(
          firstTask,
          secondTask);

      // 5. Somente um worker pode reivindicar a fatura.
      Assert.Equal(
          1,
          workerResults.Sum(x => x.Count));

      Assert.Equal(
          1,
          workerResults.Count(x => x.Count == 1));

      Assert.Equal(
          1,
          workerResults.Count(x => x.Count == 0));

      var claim = Assert.Single(
          workerResults.SelectMany(x => x));

      Assert.NotEqual(Guid.Empty, claim.LockId);

      // 6. Confirma o lease persistido diretamente no PostgreSQL.
      await using var verificationDb = CreateDbContext();

      var persisted = await verificationDb.Invoices
          .AsNoTracking()
          .SingleAsync(x => x.Id == invoiceId);

      Assert.Equal(
          InvoiceStatus.PaymentUnknown,
          persisted.Status);

      Assert.Equal(
          claim.LockId,
          persisted.PaymentReconciliationLockId);

      Assert.Equal(
          clock.GetUtcNow().AddMinutes(1),
          persisted.PaymentReconciliationLockedUntil);
    }
    finally
    {
      // 7. Limpa os dados mesmo se alguma asserção falhar.
      await using var cleanupDb = CreateDbContext();

      await CleanupPaymentTestDataAsync(
          cleanupDb,
          customerId,
          invoiceId,
          operationId);
    }
  }

  [Fact]
  public async Task ReconciliationLease_ShouldPreserveNewLease_WhenOldWorkerAttemptsCompletion()
  {
    var customerId = Guid.NewGuid();
    var invoiceId = Guid.NewGuid();
    var operationId = Guid.NewGuid();

    var clock = new MutableTimeProvider(
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    await using (var setupDb = CreateDbContext())
    {
      await CreatePaymentTestDataAsync(
          setupDb, customerId, invoiceId, operationId);
    }

    try
    {
      // 1. Coloca a fatura em PaymentUnknown.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var started = await repository.StartPaymentAsync(invoiceId);
        Assert.NotNull(started);

        var unknown = await repository.CompletePaymentAsync(
            invoiceId,
            PaymentOutcome.Unknown);

        Assert.Equal("PaymentUnknown", unknown.Status);
      }

      // 2. Worker A obtém o primeiro lease.
      Guid firstLockId;

      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var claims = await repository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));

        var claim = Assert.Single(claims);
        firstLockId = claim.LockId;
      }

      // 3. Enquanto o lease está ativo, Worker B não pode obter a fatura.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var claims = await repository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));

        Assert.Empty(claims);
      }

      // 4. Simula a expiração do lease de A.
      clock.Advance(TimeSpan.FromMinutes(1));

      // 5. Worker B obtém um novo lease.
      Guid secondLockId;

      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var claims = await repository.ClaimInvoicesForReconciliationAsync(
            1,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(1));

        var claim = Assert.Single(claims);
        secondLockId = claim.LockId;
      }

      Assert.NotEqual(firstLockId, secondLockId);

      // 6. Worker A tenta concluir usando seu token expirado.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.CompletePaymentAsync(
                invoiceId,
                PaymentOutcome.Approved,
                externalPaymentId: "external-payment-old-worker",
                reconciliationLockId: firstLockId));
      }

      // 7. Confirma que o lease de B continua intacto no PostgreSQL.
      await using (var db = CreateDbContext())
      {
        var persisted = await db.Invoices
            .AsNoTracking()
            .SingleAsync(x => x.Id == invoiceId);

        Assert.Equal(
            InvoiceStatus.PaymentUnknown,
            persisted.Status);

        Assert.Equal(
            secondLockId,
            persisted.PaymentReconciliationLockId);

        Assert.Equal(
            clock.GetUtcNow().AddMinutes(1),
            persisted.PaymentReconciliationLockedUntil);

        Assert.Null(persisted.ExternalPaymentId);
      }

      // 8. Worker B conclui com seu próprio token.
      await using (var db = CreateDbContext())
      {
        var repository = new InvoiceRepository(db, clock);

        var result = await repository.CompletePaymentAsync(
            invoiceId,
            PaymentOutcome.Approved,
            externalPaymentId: "external-payment-new-worker",
            reconciliationLockId: secondLockId);

        Assert.Equal("Paid", result.Status);
      }

      // 9. Verifica o estado final e os eventos persistidos.
      await using (var db = CreateDbContext())
      {
        var persisted = await db.Invoices
            .AsNoTracking()
            .SingleAsync(x => x.Id == invoiceId);

        Assert.Equal(InvoiceStatus.Paid, persisted.Status);

        Assert.Equal(
            "external-payment-new-worker",
            persisted.ExternalPaymentId);

        Assert.Null(persisted.PaymentReconciliationLockId);
        Assert.Null(persisted.PaymentReconciliationLockedUntil);

        var messages = await db.OutboxMessages
            .AsNoTracking()
            .Where(x => x.AggregateId == invoiceId)
            .Select(x => x.MessageType)
            .ToListAsync();

        Assert.Equal(2, messages.Count);
        Assert.Contains("InvoicePaymentUnknown.v1", messages);
        Assert.Contains("InvoicePaid.v1", messages);
      }
    }
    finally
    {
      await using var cleanupDb = CreateDbContext();

      await CleanupPaymentTestDataAsync(
          cleanupDb,
          customerId,
          invoiceId,
          operationId);
    }
  }

  private sealed class InvoiceTestDbContextFactory
      : IDbContextFactory<VehicleBillingDbContext>
  {
    private readonly DbContextOptions<VehicleBillingDbContext> _options;

    public InvoiceTestDbContextFactory()
    {
      var connectionString =
          Environment.GetEnvironmentVariable(
              "VEHICLE_BILLING_TEST_CONNECTION_STRING");

      if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException(
            "Configure VEHICLE_BILLING_TEST_CONNECTION_STRING.");

      var connection =
          new Npgsql.NpgsqlConnectionStringBuilder(connectionString);

      if (connection.Database != "vehicle_billing_test")
        throw new InvalidOperationException(
            "The integration test database must be vehicle_billing_test.");

      _options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
          .UseNpgsql(connectionString)
          .Options;
    }

    public VehicleBillingDbContext CreateDbContext()
        => new VehicleBillingDbContext(_options);
  }
  private sealed class ControlledPaymentProvider : IPaymentProvider
  {
    private readonly System.Collections.Concurrent.ConcurrentDictionary<
        string,
        PaymentResult> _payments = new();

    private readonly TaskCompletionSource<bool> _processStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource<bool> _allowProcessCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _processCallCount;
    private int _lookupCallCount;

    public Task ProcessStarted => _processStarted.Task;

    public int ProcessCallCount => Volatile.Read(ref _processCallCount);

    public int LookupCallCount => Volatile.Read(ref _lookupCallCount);

    public async Task<PaymentResult> ProcessPaymentAsync(
        PaymentRequest request,
        CancellationToken cancellationToken = default)
    {
      Interlocked.Increment(ref _processCallCount);

      var result = new PaymentResult(
          PaymentOutcome.Approved,
          $"PAY-{request.IdempotencyKey}",
          null);

      _payments.TryAdd(request.IdempotencyKey, result);

      _processStarted.TrySetResult(true);

      await _allowProcessCompletion.Task.WaitAsync(cancellationToken);

      return result;
    }

    public Task<PaymentResult?> GetPaymentAsync(
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();

      Interlocked.Increment(ref _lookupCallCount);

      _payments.TryGetValue(idempotencyKey, out var payment);

      return Task.FromResult<PaymentResult?>(payment);
    }

    public void ReleaseProcess()
    {
      _allowProcessCompletion.TrySetResult(true);
    }
  }
}




