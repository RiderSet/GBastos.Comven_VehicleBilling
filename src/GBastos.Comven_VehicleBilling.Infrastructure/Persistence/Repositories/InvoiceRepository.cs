using System.Text.Json;
using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.Abstractions.Payments;
using Comven_VehicleBilling.Application.Invoices;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.Rules;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Comven_VehicleBilling.Infrastructure.Persistence.Repositories;

public sealed class InvoiceRepository : IInvoiceRepository
{
  private readonly VehicleBillingDbContext _dbContext;
  private readonly TimeProvider _timeProvider;

  public InvoiceRepository(
      VehicleBillingDbContext dbContext,
      TimeProvider timeProvider)
  {
    _dbContext = dbContext
        ?? throw new ArgumentNullException(nameof(dbContext));

    _timeProvider = timeProvider
        ?? throw new ArgumentNullException(nameof(timeProvider));
  }

  public async Task<InvoiceDto> CreateAsync(
      CreateInvoiceCommand command,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(command);

    if (command.CustomerId == Guid.Empty)
      throw new ArgumentException(
          "CustomerId cannot be empty.",
          nameof(command.CustomerId));

    var billingPeriod = BillingPeriod.ForMonth(
        command.ReferenceDate.Year,
        command.ReferenceDate.Month);

    var periodStart = billingPeriod.StartDate;
    var periodEnd = billingPeriod.EndDateExclusive;

    await using var transaction =
        await _dbContext.Database.BeginTransactionAsync(
            cancellationToken);

    try
    {
      // 1. Bloqueia o cliente para serializar
      // a geraÃ§Ã£o de faturas do mesmo cliente.
      var customer = await _dbContext.Customers
          .FromSqlInterpolated(
              $"SELECT * FROM customers WHERE id = {command.CustomerId} FOR UPDATE")
          .SingleOrDefaultAsync(cancellationToken);

      if (customer is null)
        throw new InvalidOperationException(
            "Customer not found.");

      if (customer.Plan != CustomerPlan.Postpaid)
        throw new InvalidOperationException(
            "Invoices can only be generated for postpaid customers.");

      // 2. Captura um Ãºnico instante para toda a operaÃ§Ã£o.
      var now = _timeProvider.GetUtcNow();

      // 3. Verifica se a fatura jÃ¡ foi gerada.
      // Uma nova tentativa deve retornar a fatura existente.
      var existingInvoice = await _dbContext.Invoices
          .AsNoTracking()
          .Include(invoice => invoice.Items)
          .Where(invoice =>
              invoice.CustomerId == command.CustomerId
              && invoice.PeriodStart == periodStart
              && invoice.PeriodEnd == periodEnd
              && invoice.OriginalInvoiceId == null)
          .OrderByDescending(invoice => invoice.CreatedAt)
          .FirstOrDefaultAsync(cancellationToken);

      if (existingInvoice is not null)
        return Map(existingInvoice);

      // 4. Valida o perÃ­odo antes de buscar operaÃ§Ãµes.
      if (!BillingPeriodRules.CanGenerateInvoice(
              billingPeriod,
              now))
      {
        throw new InvalidOperationException(
            "O período de faturamento ainda não pode gerar uma fatura.");
      }

      // 5. Busca as operaÃ§Ãµes pendentes do perÃ­odo.
      var periodStartUtc = new DateTimeOffset(
          periodStart.ToDateTime(TimeOnly.MinValue),
          TimeSpan.Zero);

      var periodEndUtc = new DateTimeOffset(
          periodEnd.ToDateTime(TimeOnly.MinValue),
          TimeSpan.Zero);

      var operations = await _dbContext.Operations
          .Where(operation =>
              operation.CustomerId == command.CustomerId
              && operation.Status == OperationStatus.AwaitingInvoice
              && operation.CreatedAt >= periodStartUtc
              && operation.CreatedAt < periodEndUtc)
          .OrderBy(operation => operation.CreatedAt)
          .ThenBy(operation => operation.Id)
          .ToListAsync(cancellationToken);

      if (operations.Count == 0)
      {
        throw new InvalidOperationException(
            "There are no pending operations for the billing period.");
      }

      // 6. Cria a fatura.
      var invoice = new Invoice(
          Guid.NewGuid(),
          command.CustomerId,
          periodStart,
          periodEnd,
          now);

      foreach (var operation in operations)
      {
        var item = new InvoiceItem(
            invoice.Id,
            operation.Id,
            operation.Amount);

        invoice.AddItem(item);

        operation.MarkInvoiced(
            invoice.Id,
            now);
      }

      invoice.FinalizeInvoice();

      _dbContext.Invoices.Add(invoice);

      // 7. Registra o evento na Outbox.
      var eventId = Guid.NewGuid();

      var payload = JsonSerializer.Serialize(new
      {
        EventId = eventId,
        InvoiceId = invoice.Id,
        CustomerId = invoice.CustomerId,
        PeriodStart = invoice.PeriodStart,
        PeriodEnd = invoice.PeriodEnd,
        Total = invoice.Total.Amount,
        CreatedAt = invoice.CreatedAt,
        Items = invoice.Items.Select(item => new
        {
          OperationId = item.OperationId,
          Amount = item.Amount.Amount
        })
      });

      _dbContext.OutboxMessages.Add(
          new OutboxMessage(
              eventId,
              "InvoiceCreated.v1",
              invoice.Id,
              payload));

      // 8. Persiste fatura, itens, operaÃ§Ãµes e Outbox
      // na mesma transaÃ§Ã£o.
      await _dbContext.SaveChangesAsync(cancellationToken);

      if (transaction is not null)
        await transaction.CommitAsync(cancellationToken);

      return Map(invoice);
    }
    catch
    {
      if (_dbContext.Database.CurrentTransaction is not null)
        await transaction.RollbackAsync(CancellationToken.None);

      throw;
    }
  }

  public async Task<InvoiceDto> CreateSupplementaryAsync(
      CreateSupplementaryInvoiceCommand command,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(command);

    if (command.CustomerId == Guid.Empty)
      throw new ArgumentException(
          "CustomerId cannot be empty.",
          nameof(command.CustomerId));

    if (command.OriginalInvoiceId == Guid.Empty)
      throw new ArgumentException(
          "OriginalInvoiceId cannot be empty.",
          nameof(command.OriginalInvoiceId));

    ArgumentException.ThrowIfNullOrWhiteSpace(
        command.IdempotencyKey);

    var idempotencyKey = command.IdempotencyKey.Trim();

    if (idempotencyKey.Length > 200)
      throw new ArgumentException(
          "IdempotencyKey cannot exceed 200 characters.",
          nameof(command.IdempotencyKey));

    var transaction = _dbContext.Database.CurrentTransaction;
    var ownsTransaction = transaction is null;

    if (ownsTransaction)
    {
      transaction = await _dbContext.Database.BeginTransactionAsync(
          cancellationToken);
    }

    var activeTransaction = transaction
        ?? throw new InvalidOperationException(
            "Unable to establish an active database transaction.");

    await using var ownedTransaction =
        ownsTransaction ? activeTransaction : null;

    var transactionCommitted = false;

    try
    {
      // Serializa a geraÃ§Ã£o de faturas do mesmo cliente.
      var customer = await _dbContext.Customers
          .FromSqlInterpolated(
              $"SELECT * FROM customers WHERE id = {command.CustomerId} FOR UPDATE")
          .SingleOrDefaultAsync(cancellationToken);

      if (customer is null)
        throw new InvalidOperationException(
            "Customer not found.");

      if (customer.Plan != CustomerPlan.Postpaid)
        throw new InvalidOperationException(
            "Supplementary invoices can only be generated for postpaid customers.");

      var originalInvoice = await _dbContext.Invoices
          .AsNoTracking()
          .SingleOrDefaultAsync(
              invoice => invoice.Id == command.OriginalInvoiceId,
              cancellationToken);

      if (originalInvoice is null)
        throw new InvalidOperationException(
            "Original invoice not found.");

      if (originalInvoice.CustomerId != command.CustomerId)
        throw new InvalidOperationException(
            "The original invoice does not belong to the informed customer.");

      if (originalInvoice.OriginalInvoiceId.HasValue)
        throw new InvalidOperationException(
            "A supplementary invoice cannot be used as the original invoice.");

      // A idempotÃªncia Ã© verificada antes das demais regras de criaÃ§Ã£o.
      var existingInvoice = await _dbContext.Invoices
          .AsNoTracking()
          .Include(invoice => invoice.Items)
          .SingleOrDefaultAsync(
              invoice =>
                  invoice.OriginalInvoiceId == command.OriginalInvoiceId
                  && invoice.IdempotencyKey == idempotencyKey,
              cancellationToken);

      if (existingInvoice is not null)
        return Map(existingInvoice);

      // Somente faturas geradas e disponÃ­veis para cobranÃ§a
      // podem originar uma fatura complementar.
      if (originalInvoice.Status != InvoiceStatus.PaymentPending
          && originalInvoice.Status != InvoiceStatus.Paid)
      {
        throw new InvalidOperationException(
            "The original invoice must be awaiting payment or already paid.");
      }

      var now = _timeProvider.GetUtcNow();

      var periodStartUtc = new DateTimeOffset(
          originalInvoice.PeriodStart.ToDateTime(TimeOnly.MinValue),
          TimeSpan.Zero);

      var periodEndUtc = new DateTimeOffset(
          originalInvoice.PeriodEnd.ToDateTime(TimeOnly.MinValue),
          TimeSpan.Zero);

      // Somente operaÃ§Ãµes ainda nÃ£o faturadas dentro do perÃ­odo
      // da fatura original podem entrar na complementar.
      var operations = await _dbContext.Operations
          .Where(operation =>
              operation.CustomerId == command.CustomerId
              && operation.Status == OperationStatus.AwaitingInvoice
              && operation.CreatedAt >= periodStartUtc
              && operation.CreatedAt < periodEndUtc)
          .OrderBy(operation => operation.CreatedAt)
          .ThenBy(operation => operation.Id)
          .ToListAsync(cancellationToken);

      if (operations.Count == 0)
      {
        throw new InvalidOperationException(
            "There are no pending operations for the original invoice period.");
      }

      var invoice = new Invoice(
          Guid.NewGuid(),
          command.CustomerId,
          originalInvoice.PeriodStart,
          originalInvoice.PeriodEnd,
          now,
          originalInvoice.Id,
          idempotencyKey);

      foreach (var operation in operations)
      {
        var item = new InvoiceItem(
            invoice.Id,
            operation.Id,
            operation.Amount);

        invoice.AddItem(item);

        operation.MarkInvoiced(
            invoice.Id,
            now);
      }

      invoice.FinalizeInvoice();

      _dbContext.Invoices.Add(invoice);

      // Evento especÃ­fico para permitir que os consumidores
      // distingam faturamento original de faturamento complementar.
      var eventId = Guid.NewGuid();

      var payload = JsonSerializer.Serialize(new
      {
        EventId = eventId,
        InvoiceId = invoice.Id,
        OriginalInvoiceId = originalInvoice.Id,
        IdempotencyKey = idempotencyKey,
        CustomerId = invoice.CustomerId,
        PeriodStart = invoice.PeriodStart,
        PeriodEnd = invoice.PeriodEnd,
        Total = invoice.Total.Amount,
        CreatedAt = invoice.CreatedAt,
        Items = invoice.Items.Select(item => new
        {
          OperationId = item.OperationId,
          Amount = item.Amount.Amount
        })
      });

      _dbContext.OutboxMessages.Add(
          new OutboxMessage(
              eventId,
              "SupplementaryInvoiceCreated.v1",
              invoice.Id,
              payload));

      await _dbContext.SaveChangesAsync(cancellationToken);

      if (ownsTransaction)
      {
        await activeTransaction.CommitAsync(cancellationToken);
        transactionCommitted = true;
      }

      return Map(invoice);
    }
    catch
    {
      if (ownsTransaction
          && !transactionCommitted
          && _dbContext.Database.CurrentTransaction is not null)
      {
        await activeTransaction.RollbackAsync(CancellationToken.None);
      }

      throw;
    }
  }

  public async Task<InvoiceDto?> GetByIdAsync(
      Guid id,
      CancellationToken cancellationToken = default)
  {
    if (id == Guid.Empty)
      throw new ArgumentException(
          "Invoice id cannot be empty.",
          nameof(id));

    var invoice = await _dbContext.Invoices
        .AsNoTracking()
        .Include(invoice => invoice.Items)
        .SingleOrDefaultAsync(
            invoice => invoice.Id == id,
            cancellationToken);

    return invoice is null
        ? null
        : Map(invoice);
  }

  public async Task<IReadOnlyList<InvoiceDto>> GetAllAsync(
      Guid? customerId = null,
      CancellationToken cancellationToken = default)
  {
    var query = _dbContext.Invoices
        .AsNoTracking()
        .Include(invoice => invoice.Items)
        .AsQueryable();

    if (customerId.HasValue)
    {
      query = query.Where(
          invoice => invoice.CustomerId == customerId.Value);
    }

    var invoices = await query
        .OrderByDescending(invoice => invoice.CreatedAt)
        .ToListAsync(cancellationToken);

    return invoices
        .Select(Map)
        .ToList();
  }

  public async Task<InvoiceDto?> StartPaymentAsync(
      Guid invoiceId,
      CancellationToken cancellationToken = default)
  {
    if (invoiceId == Guid.Empty)
      throw new ArgumentException(
          "Invoice id cannot be empty.",
          nameof(invoiceId));

    var transaction = _dbContext.Database.CurrentTransaction;
    var ownsTransaction = transaction is null;

    if (ownsTransaction)
    {
      transaction = await _dbContext.Database.BeginTransactionAsync(
          cancellationToken);
    }

    var activeTransaction = transaction
        ?? throw new InvalidOperationException(
            "Unable to establish an active database transaction.");

    await using var ownedTransaction =
        ownsTransaction ? activeTransaction : null;

    var transactionCommitted = false;

    try
    {
      var invoice = await _dbContext.Invoices
          .FromSqlInterpolated(
              $"SELECT * FROM invoices WHERE id = {invoiceId} FOR UPDATE")
          .Include(invoice => invoice.Items)
          .SingleOrDefaultAsync(cancellationToken);

      if (invoice is null)
      {
        if (ownsTransaction)
        {
          await activeTransaction.CommitAsync(cancellationToken);
          transactionCommitted = true;
        }

        return null;
      }

      if (invoice.Status != InvoiceStatus.PaymentPending)
      {
        if (ownsTransaction)
        {
          await activeTransaction.CommitAsync(cancellationToken);
          transactionCommitted = true;
        }

        return null;
      }

      invoice.StartPayment(_timeProvider.GetUtcNow());

      await _dbContext.SaveChangesAsync(cancellationToken);

      if (ownsTransaction)
      {
        await activeTransaction.CommitAsync(cancellationToken);
        transactionCommitted = true;
      }

      return Map(invoice);
    }
    catch
    {
      if (ownsTransaction
          && !transactionCommitted
          && _dbContext.Database.CurrentTransaction is not null)
      {
        await activeTransaction.RollbackAsync(CancellationToken.None);
      }

      throw;
    }
  }
  public async Task<IReadOnlyList<InvoiceReconciliationClaim>>
      ClaimInvoicesForReconciliationAsync(
          int batchSize,
          TimeSpan processingTimeout,
          TimeSpan leaseDuration,
          CancellationToken cancellationToken = default)
  {
    if (batchSize < 1 || batchSize > 100)
      throw new ArgumentOutOfRangeException(nameof(batchSize));

    if (processingTimeout <= TimeSpan.Zero)
      throw new ArgumentOutOfRangeException(nameof(processingTimeout));

    if (leaseDuration <= TimeSpan.Zero)
      throw new ArgumentOutOfRangeException(nameof(leaseDuration));

    var now = _timeProvider.GetUtcNow();
    var processingCutoff = now - processingTimeout;
    var lockedUntil = now + leaseDuration;

    await using var transaction =
        await _dbContext.Database.BeginTransactionAsync(
            cancellationToken);

    var claimedInvoices = await _dbContext.Invoices
        .FromSqlInterpolated($"""
            WITH candidates AS
            (
                SELECT id
                FROM invoices
                WHERE
                    (
                        status = {(int)InvoiceStatus.PaymentUnknown}
                        OR
                        (
                            status = {(int)InvoiceStatus.PaymentProcessing}
                            AND payment_started_at <= {processingCutoff}
                        )
                    )
                    AND
                    (
                        payment_reconciliation_locked_until IS NULL
                        OR payment_reconciliation_locked_until <= {now}
                    )
                ORDER BY
                    COALESCE(payment_started_at, created_at),
                    created_at,
                    id
                FOR UPDATE SKIP LOCKED
                LIMIT {batchSize}
            )
            UPDATE invoices AS invoice
            SET
                payment_reconciliation_lock_id = gen_random_uuid(),
                payment_reconciliation_locked_until = {lockedUntil}
            FROM candidates
            WHERE invoice.id = candidates.id
            RETURNING invoice.*
            """)
        .AsNoTracking()
        .ToListAsync(cancellationToken);

    await transaction.CommitAsync(cancellationToken);

    return claimedInvoices
        .Where(invoice => invoice.PaymentReconciliationLockId.HasValue)
        .Select(invoice => new InvoiceReconciliationClaim(
            invoice.Id,
            invoice.PaymentReconciliationLockId!.Value))
        .ToList();
  }
  public async Task<InvoiceDto> CompletePaymentAsync(
      Guid invoiceId,
      PaymentOutcome outcome,
      CancellationToken cancellationToken = default,
      string? externalPaymentId = null,
      Guid? reconciliationLockId = null)
  {
    if (invoiceId == Guid.Empty)
      throw new ArgumentException(
          "Invoice id cannot be empty.",
          nameof(invoiceId));

    await using var transaction =
        await _dbContext.Database.BeginTransactionAsync(
            cancellationToken);

    var invoice = await _dbContext.Invoices
        .FromSqlInterpolated(
            $"SELECT * FROM invoices WHERE id = {invoiceId} FOR UPDATE")
        .Include(invoice => invoice.Items)
        .SingleOrDefaultAsync(cancellationToken);

    if (invoice is null)
      throw new InvalidOperationException("Invoice not found.");

    // O EF Core pode devolver uma entidade jÃ¡ rastreada,
    // sem atualizar seus valores com os dados do PostgreSQL.
    // Recarrega a fatura enquanto a transaÃ§Ã£o mantÃ©m o FOR UPDATE.
    await _dbContext.Entry(invoice).ReloadAsync(cancellationToken);

    // Fencing: somente o proprietário do lease vigente pode
    // concluir uma reconciliação.
    var reconciliationNow = _timeProvider.GetUtcNow();

    if (reconciliationLockId.HasValue)
    {
      if (invoice.PaymentReconciliationLockId != reconciliationLockId ||
          invoice.PaymentReconciliationLockedUntil is null ||
          invoice.PaymentReconciliationLockedUntil <= reconciliationNow)
      {
        throw new InvalidOperationException(
            "Lease de reconciliação perdido ou expirado. O resultado do pagamento não foi persistido.");
      }

      // Libera o lease na mesma transação da conclusão.
      invoice.ReleasePaymentReconciliationLock();
    }
    else if (invoice.PaymentReconciliationLockId.HasValue)
    {
      // Impede que o processamento inicial sobrescreva
      // uma fatura já reclamada para reconciliação.
      throw new InvalidOperationException(
          "A fatura está reservada para reconciliação. O pagamento não pode ser concluído sem o LockId.");
    }

    if (!string.IsNullOrWhiteSpace(externalPaymentId))
    {
      invoice.RegisterExternalPaymentId(
          externalPaymentId);
    }

    var targetStatus = outcome switch
    {
      PaymentOutcome.Approved =>
          InvoiceStatus.Paid,

      PaymentOutcome.Rejected =>
          InvoiceStatus.PaymentFailed,

      PaymentOutcome.Unknown =>
          InvoiceStatus.PaymentUnknown,

      _ => throw new ArgumentOutOfRangeException(
          nameof(outcome))
    };

    // Uma repetiÃ§Ã£o do mesmo resultado Ã© idempotente.
    if (invoice.Status == targetStatus)
    {
      try
      {
        await _dbContext.SaveChangesAsync(cancellationToken);
      }
      catch (DbUpdateException exception)
          when (IsExternalPaymentIdUniqueViolation(exception))
      {
        // A transaÃ§Ã£o PostgreSQL que sofreu a violaÃ§Ã£o
        // nÃ£o pode continuar sendo utilizada.
        await transaction.RollbackAsync(CancellationToken.None);

        // Descarta as entidades rastreadas pelo EF Core.
        _dbContext.ChangeTracker.Clear();

        throw new ExternalPaymentIdConflictException(exception);
      }

      if (transaction is not null)
        await transaction.CommitAsync(cancellationToken);

      return Map(invoice);
    }

    // A conclusÃ£o pode ocorrer:
    // - durante o processamento inicial;
    // - durante a reconciliaÃ§Ã£o de PaymentUnknown.
    if (invoice.Status != InvoiceStatus.PaymentProcessing &&
        invoice.Status != InvoiceStatus.PaymentUnknown)
    {
      throw new InvalidOperationException(
          "Invoice is not in payment processing or unknown status.");
    }

    switch (outcome)
    {
      case PaymentOutcome.Approved:
        invoice.MarkPaid();
        break;

      case PaymentOutcome.Rejected:
        invoice.MarkPaymentFailed();
        break;

      case PaymentOutcome.Unknown:
        invoice.MarkPaymentUnknown();
        break;
    }

    var eventId = Guid.NewGuid();

    var messageType = outcome switch
    {
      PaymentOutcome.Approved =>
          "InvoicePaid.v1",

      PaymentOutcome.Rejected =>
          "InvoicePaymentFailed.v1",

      PaymentOutcome.Unknown =>
          "InvoicePaymentUnknown.v1",

      _ => throw new ArgumentOutOfRangeException(
          nameof(outcome))
    };

    var payload = JsonSerializer.Serialize(new
    {
      EventId = eventId,
      InvoiceId = invoice.Id,
      CustomerId = invoice.CustomerId,
      Amount = invoice.Total.Amount,
      Status = invoice.Status.ToString(),
      OccurredAt = _timeProvider.GetUtcNow()
    });

    _dbContext.OutboxMessages.Add(
        new OutboxMessage(
            eventId,
            messageType,
            invoice.Id,
            payload));

    // Persiste o estado da fatura e o evento Outbox
    // na mesma transaÃ§Ã£o.
    try
    {
      await _dbContext.SaveChangesAsync(cancellationToken);
    }
    catch (DbUpdateException exception)
        when (IsExternalPaymentIdUniqueViolation(exception))
    {
      await transaction.RollbackAsync(CancellationToken.None);
      _dbContext.ChangeTracker.Clear();

      throw new ExternalPaymentIdConflictException(exception);
    }

    await transaction.CommitAsync(cancellationToken);

    return Map(invoice);
  }

  private static bool IsExternalPaymentIdUniqueViolation(
    DbUpdateException exception)
  {
    for (Exception? current = exception;
         current is not null;
         current = current.InnerException)
    {
      if (current is PostgresException postgresException &&
          postgresException.SqlState == PostgresErrorCodes.UniqueViolation &&
          string.Equals(
              postgresException.ConstraintName,
              "IX_invoices_external_payment_id",
              StringComparison.Ordinal))
      {
        return true;
      }
    }

    return false;
  }

  private static InvoiceDto Map(Invoice invoice)
      => new(
          invoice.Id,
          invoice.CustomerId,
          invoice.PeriodStart,
          invoice.PeriodEnd,
          invoice.Total.Amount,
          invoice.Status.ToString(),
          invoice.CreatedAt,
          invoice.OriginalInvoiceId,
          invoice.Items
              .Select(item => new InvoiceItemDto(
                  item.OperationId,
                  item.Amount.Amount))
              .ToList())
      {
        ExternalPaymentId = invoice.ExternalPaymentId
      };
}


