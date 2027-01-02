using Comven_VehicleBilling.Application.Abstractions.Payments;
using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.Invoices;
using Comven_VehicleBilling.WorkerService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Comven_VehicleBilling.UnitTests.Invoices;

public sealed class InvoicePaymentServiceTests
{
  private readonly FakeInvoiceRepository _repository = new();
  private readonly FakePaymentProvider _provider = new();

  // public Exception? ExceptionOnGetPayment { get; set; }

  private InvoicePaymentService CreateService() =>
      new(_repository, _provider);

  [Theory]
  [InlineData(PaymentOutcome.Approved, "Paid")]
  [InlineData(PaymentOutcome.Rejected, "PaymentFailed")]
  [InlineData(PaymentOutcome.Unknown, "PaymentUnknown")]
  public async Task PayAsync_ShouldProcessAndPersistProviderOutcome(
      PaymentOutcome outcome,
      string expectedStatus)
  {
    _provider.Result = new PaymentResult(outcome, "external-001", null);

    var result = await CreateService().PayAsync(_repository.Invoice.Id);

    Assert.Equal(1, _provider.Calls);
    Assert.Equal(1, _repository.StartPaymentCalls);
    Assert.Equal(1, _repository.CompletePaymentCalls);
    Assert.Equal(outcome, _repository.LastOutcome);
    Assert.Equal(expectedStatus, result.Status);

    Assert.NotNull(_provider.LastRequest);
    Assert.Equal(_repository.Invoice.Id, _provider.LastRequest.InvoiceId);
    Assert.Equal(_repository.Invoice.CustomerId, _provider.LastRequest.CustomerId);
    Assert.Equal(_repository.Invoice.Amount, _provider.LastRequest.Amount);
    Assert.Equal(
        _repository.Invoice.Id.ToString("N"),
        _provider.LastRequest.IdempotencyKey);
  }

  [Theory]
  [InlineData("PaymentUnknown")]
  [InlineData("PaymentProcessing")]
  public async Task PayAsync_ShouldNotReconcileExistingPayment(
      string status)
  {
    var invoice = FakeInvoiceRepository.CreateInvoice(status);

    _repository.StartPaymentResult = null;
    _repository.ExistingInvoice = invoice;

    var result = await CreateService().PayAsync(invoice.Id);

    Assert.Equal(status, result.Status);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(0, _provider.GetPaymentCalls);
    Assert.Equal(0, _repository.CompletePaymentCalls);
    Assert.Equal(1, _repository.GetByIdCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldCompleteUnknownPaymentAsApproved()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;

    _provider.ReconciliationResult =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-reconciled-001",
            null);

    var result = await CreateService().ReconcileClaimedAsync(
        invoice.Id,
        lockId);

    Assert.Equal("Paid", result.Status);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(1, _provider.GetPaymentCalls);

    Assert.Equal(
        invoice.Id.ToString("N"),
        _provider.LastQueriedIdempotencyKey);

    Assert.Equal(PaymentOutcome.Approved, _repository.LastOutcome);
    Assert.Equal(
        "external-reconciled-001",
        _repository.LastExternalPaymentId);

    Assert.Equal(lockId, _repository.LastReconciliationLockId);
    Assert.Equal(1, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldKeepUnknownWhenProviderDoesNotFindPayment()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;
    _provider.ReconciliationResult = null;

    _provider.Result =
        new PaymentResult(
            PaymentOutcome.Unknown,
            null,
            "Ainda inconclusivo");

    var result = await CreateService().ReconcileClaimedAsync(
        invoice.Id,
        lockId);

    Assert.Equal("PaymentUnknown", result.Status);
    Assert.Equal(1, _provider.GetPaymentCalls);
    Assert.Equal(1, _provider.Calls);

    Assert.Equal(
        invoice.Id.ToString("N"),
        _provider.LastQueriedIdempotencyKey);

    Assert.NotNull(_provider.LastRequest);
    Assert.Equal(
        invoice.Id.ToString("N"),
        _provider.LastRequest.IdempotencyKey);

    Assert.Equal(PaymentOutcome.Unknown, _repository.LastOutcome);
    Assert.Equal(lockId, _repository.LastReconciliationLockId);
    Assert.Equal(1, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldRecoverInterruptedProcessingPayment()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentProcessing");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;

    _provider.ReconciliationResult =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-recovered-001",
            null);

    var result = await CreateService().ReconcileClaimedAsync(
        invoice.Id,
        lockId);

    Assert.Equal("Paid", result.Status);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(1, _provider.GetPaymentCalls);

    Assert.Equal(
        invoice.Id.ToString("N"),
        _provider.LastQueriedIdempotencyKey);

    Assert.Equal(PaymentOutcome.Approved, _repository.LastOutcome);
    Assert.Equal(
        "external-recovered-001",
        _repository.LastExternalPaymentId);

    Assert.Equal(lockId, _repository.LastReconciliationLockId);
    Assert.Equal(1, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldRetryWithSameIdempotencyKeyWhenProviderDoesNotFindPayment()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentProcessing");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;
    _provider.ReconciliationResult = null;

    _provider.Result =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-retried-001",
            null);

    var result = await CreateService().ReconcileClaimedAsync(
        invoice.Id,
        lockId);

    Assert.Equal("Paid", result.Status);
    Assert.Equal(1, _provider.GetPaymentCalls);
    Assert.Equal(1, _provider.Calls);

    Assert.NotNull(_provider.LastRequest);

    Assert.Equal(invoice.Id, _provider.LastRequest.InvoiceId);
    Assert.Equal(invoice.CustomerId, _provider.LastRequest.CustomerId);
    Assert.Equal(invoice.Amount, _provider.LastRequest.Amount);

    Assert.Equal(
        invoice.Id.ToString("N"),
        _provider.LastRequest.IdempotencyKey);

    Assert.Equal(PaymentOutcome.Approved, _repository.LastOutcome);
    Assert.Equal(
        "external-retried-001",
        _repository.LastExternalPaymentId);

    Assert.Equal(lockId, _repository.LastReconciliationLockId);
    Assert.Equal(1, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldKeepUnknownWhenProviderReturnsUnknown()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;

    _provider.ReconciliationResult =
        new PaymentResult(
            PaymentOutcome.Unknown,
            null,
            "Ainda inconclusivo");

    var result = await CreateService().ReconcileClaimedAsync(
        invoice.Id,
        lockId);

    Assert.Equal("PaymentUnknown", result.Status);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(1, _provider.GetPaymentCalls);
    Assert.Equal(PaymentOutcome.Unknown, _repository.LastOutcome);
    Assert.Equal(lockId, _repository.LastReconciliationLockId);
    Assert.Equal(1, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldNotCompleteWhenProviderThrows()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;

    var expectedException =
        new InvalidOperationException("Provider unavailable");

    _provider.ExceptionToThrow = expectedException;

    var exception = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().ReconcileClaimedAsync(
            invoice.Id,
            lockId));

    Assert.Same(expectedException, exception);
    Assert.Equal(1, _provider.GetPaymentCalls);
    Assert.Equal(1, _provider.Calls);
    Assert.Equal(0, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldNotChargeWhenProviderLookupThrows()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice = invoice;

    var expectedException =
        new InvalidOperationException("Provider unavailable during lookup");

    _provider.ExceptionOnGetPayment = expectedException;

    var exception = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().ReconcileClaimedAsync(
            invoice.Id,
            lockId));

    Assert.Same(expectedException, exception);

    Assert.Equal(1, _provider.GetPaymentCalls);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(0, _repository.CompletePaymentCalls);

    Assert.Equal("PaymentUnknown", invoice.Status);
  }

  [Fact]
  public async Task PayAsync_ShouldNotCallProviderWhenPaymentCannotStart()
  {
    _repository.StartPaymentResult = null;

    var result = await CreateService().PayAsync(_repository.Invoice.Id);

    var expectedInvoice = _repository.ExistingInvoice
        ?? throw new InvalidOperationException(
            "Fatura esperada não configurada.");

    Assert.Equal(expectedInvoice.Id, result.Id);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(0, _repository.CompletePaymentCalls);
    Assert.Equal(1, _repository.GetByIdCalls);
  }

  [Fact]
  public async Task PayAsync_ShouldThrowWhenInvoiceDoesNotExist()
  {
    _repository.StartPaymentResult = null;
    _repository.ExistingInvoice = null;

    var exception = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().PayAsync(Guid.NewGuid()));

    Assert.Equal("Fatura não encontrada.", exception.Message);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(0, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task PayAsync_ShouldMarkPaymentUnknownWhenProviderThrows()
  {
    var expectedException =
        new InvalidOperationException("Provider unavailable");

    _provider.ExceptionToThrow = expectedException;

    var exception = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().PayAsync(_repository.Invoice.Id));

    Assert.Same(expectedException, exception);
    Assert.Equal(1, _provider.Calls);
    Assert.Equal(1, _repository.CompletePaymentCalls);
    Assert.Equal(PaymentOutcome.Unknown, _repository.LastOutcome);
    Assert.Equal(CancellationToken.None, _repository.LastCompletionToken);
  }

  [Fact]
  public async Task PayAsync_ShouldReconcilePaymentAfterProviderTimeoutWithoutDuplicateCharge()
  {
    var expectedException =
        new InvalidOperationException("Response timeout");

    _provider.Result =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-timeout-001",
            null);

    _provider.ExceptionAfterProcessing = expectedException;

    var firstException = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().PayAsync(_repository.Invoice.Id));

    Assert.Same(expectedException, firstException);
    Assert.Equal(1, _provider.Calls);
    Assert.Equal(1, _repository.CompletePaymentCalls);
    Assert.Equal(PaymentOutcome.Unknown, _repository.LastOutcome);

    var invoiceId = _repository.Invoice.Id;

    _repository.StartPaymentResult = null;
    _repository.ExistingInvoice =
        FakeInvoiceRepository.CreateInvoice(
            "PaymentUnknown",
            invoiceId,
            _repository.Invoice.CustomerId);

    var lockId = Guid.NewGuid();

    var result = await CreateService().ReconcileClaimedAsync(
        invoiceId,
        lockId);

    Assert.Equal("Paid", result.Status);

    // A primeira tentativa já foi processada pelo provedor.
    // A reconciliação deve consultar o resultado persistido,
    // sem executar uma segunda cobrança.
    Assert.Equal(1, _provider.Calls);
    Assert.Equal(1, _provider.GetPaymentCalls);

    Assert.Equal(2, _repository.CompletePaymentCalls);
    Assert.Equal(PaymentOutcome.Approved, _repository.LastOutcome);

    Assert.Equal(
        "external-timeout-001",
        _repository.LastExternalPaymentId);

    Assert.Equal(lockId, _repository.LastReconciliationLockId);
  }

  [Fact]
  public async Task PayAsync_ShouldReconcileApprovedPaymentAfterPersistenceFailureWithoutDuplicateCharge()
  {
    var expectedException =
        new InvalidOperationException("Database unavailable");

    var approvedPayment = new PaymentResult(
        PaymentOutcome.Approved,
        "external-persistence-001",
        null);

    _provider.Result = approvedPayment;
    _provider.ReconciliationResult = approvedPayment;

    _repository.ExceptionOnCompletePayment = expectedException;

    var firstException = await Assert.ThrowsAsync<InvalidOperationException>(
        () => CreateService().PayAsync(_repository.Invoice.Id));

    Assert.Same(expectedException, firstException);

    // O provider processou o pagamento uma única vez.
    Assert.Equal(1, _provider.Calls);

    // A primeira tentativa de persistência falhou.
    Assert.Equal(1, _repository.CompletePaymentCalls);

    var invoiceId = _repository.Invoice.Id;

    // Simula a fatura que permanece em processamento.
    _repository.ExistingInvoice =
        FakeInvoiceRepository.CreateInvoice(
            "PaymentProcessing",
            invoiceId,
            _repository.Invoice.CustomerId);

    var lockId = Guid.NewGuid();

    var result = await CreateService().ReconcileClaimedAsync(
        invoiceId,
        lockId);

    // A reconciliação encontrou o pagamento já registrado.
    Assert.Equal(1, _provider.GetPaymentCalls);

    // Não houve uma segunda cobrança.
    Assert.Equal(1, _provider.Calls);

    // A segunda persistência concluiu a fatura.
    Assert.Equal(2, _repository.CompletePaymentCalls);
    Assert.Equal(PaymentOutcome.Approved, _repository.LastOutcome);

    Assert.Equal(
        "external-persistence-001",
        _repository.LastExternalPaymentId);

    Assert.Equal(lockId, _repository.LastReconciliationLockId);

    Assert.Equal("Paid", result.Status);
  }

  [Fact]
  public async Task PayAsync_ShouldNotCallProviderWhenInvoiceIsNotProcessing()
  {
    var invoice =
        FakeInvoiceRepository.CreateInvoice("PaymentPending");

    _repository.StartPaymentResult = invoice;

    var result = await CreateService().PayAsync(invoice.Id);

    Assert.Same(invoice, result);
    Assert.Equal(0, _provider.Calls);
    Assert.Equal(0, _repository.CompletePaymentCalls);
  }

  [Fact]
  public async Task PayAsync_ShouldRejectEmptyInvoiceId()
  {
    await Assert.ThrowsAsync<ArgumentException>(
        () => CreateService().PayAsync(Guid.Empty));

    Assert.Equal(0, _repository.StartPaymentCalls);
    Assert.Equal(0, _provider.Calls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldRejectEmptyInvoiceId()
  {
    await Assert.ThrowsAsync<ArgumentException>(
        () => CreateService().ReconcileClaimedAsync(
            Guid.Empty,
            Guid.NewGuid()));

    Assert.Equal(0, _repository.GetByIdCalls);
    Assert.Equal(0, _provider.Calls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldRejectEmptyLockId()
  {
    await Assert.ThrowsAsync<ArgumentException>(
        () => CreateService().ReconcileClaimedAsync(
            Guid.NewGuid(),
            Guid.Empty));

    Assert.Equal(0, _repository.GetByIdCalls);
    Assert.Equal(0, _provider.Calls);
  }

  [Fact]
  public void Constructor_ShouldRejectNullRepository()
  {
    Assert.Throws<ArgumentNullException>(
        () => new InvoicePaymentService(null!, _provider));
  }

  [Fact]
  public void Constructor_ShouldRejectNullPaymentProvider()
  {
    Assert.Throws<ArgumentNullException>(
        () => new InvoicePaymentService(_repository, null!));
  }

  [Fact]
  public async Task PayAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();

    var token = cancellation.Token;

    await CreateService().PayAsync(
        _repository.Invoice.Id,
        token);

    Assert.Equal(token, _repository.LastStartPaymentToken);
    Assert.Equal(token, _provider.LastCancellationToken);
    Assert.Equal(token, _repository.LastCompletionToken);
  }

  [Fact]
  public async Task PayAsync_ShouldForwardCancellationTokenWhenPaymentCannotStart()
  {
    using var cancellation = new CancellationTokenSource();

    var token = cancellation.Token;

    _repository.StartPaymentResult = null;

    await CreateService().PayAsync(
        _repository.Invoice.Id,
        token);

    Assert.Equal(token, _repository.LastStartPaymentToken);
    Assert.Equal(token, _repository.LastGetByIdToken);
    Assert.Equal(0, _provider.Calls);
  }

  [Fact]
  public async Task ReconcileClaimedAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();

    var token = cancellation.Token;
    var lockId = Guid.NewGuid();

    _repository.ExistingInvoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    _provider.ReconciliationResult =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-001",
            null);

    await CreateService().ReconcileClaimedAsync(
        _repository.ExistingInvoice.Id,
        lockId,
        token);

    Assert.Equal(token, _repository.LastGetByIdToken);
    Assert.Equal(token, _provider.LastGetPaymentCancellationToken);
    Assert.Equal(token, _repository.LastCompletionToken);
  }

  [Fact]
  public async Task Worker_ShouldContinueProcessingBatch_WhenProviderLookupFailsForOneInvoice()
  {
    var firstInvoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    var secondInvoice =
        FakeInvoiceRepository.CreateInvoice("PaymentUnknown");

    _repository.Claims = new[]
    {
        new InvoiceReconciliationClaim(
            firstInvoice.Id,
            Guid.NewGuid()),

        new InvoiceReconciliationClaim(
            secondInvoice.Id,
            Guid.NewGuid())
    };

    _repository.InvoicesById[firstInvoice.Id] = firstInvoice;
    _repository.InvoicesById[secondInvoice.Id] = secondInvoice;

    _repository.CompletionSignal =
        new TaskCompletionSource<Guid>(
            TaskCreationOptions.RunContinuationsAsynchronously);

    _provider.ExceptionsOnGetPayment[
        firstInvoice.Id.ToString("N")] =
        new InvalidOperationException(
            "Provider unavailable during lookup");

    _provider.ReconciliationResult =
        new PaymentResult(
            PaymentOutcome.Approved,
            "external-002",
            null);

    var services = new ServiceCollection();

    services.AddScoped<IInvoiceRepository>(
        _ => _repository);

    services.AddScoped<IPaymentProvider>(
        _ => _provider);

    services.AddScoped<InvoicePaymentService>();

    using var serviceProvider = services.BuildServiceProvider();

    var worker = new InvoiceReconciliationWorker(
        serviceProvider.GetRequiredService<IServiceScopeFactory>(),
        NullLogger<InvoiceReconciliationWorker>.Instance);

    await worker.StartAsync(CancellationToken.None);

    try
    {
      var completedInvoiceId =
          await _repository.CompletionSignal.Task.WaitAsync(
              TimeSpan.FromSeconds(5));

      Assert.Equal(secondInvoice.Id, completedInvoiceId);

      Assert.Equal(2, _provider.GetPaymentCalls);
      Assert.Equal(0, _provider.Calls);
      Assert.Equal(1, _repository.CompletePaymentCalls);
    }
    finally
    {
      await worker.StopAsync(CancellationToken.None);
    }
  }

  [Fact]
  public async Task Worker_ShouldRecoverApprovedPaymentAfterPersistenceFailureWithoutDuplicateCharge()
  {
    var expectedException =
        new InvalidOperationException("Database unavailable");

    var approvedPayment = new PaymentResult(
        PaymentOutcome.Approved,
        "external-persistence-001",
        null);

    _provider.Result = approvedPayment;
    _provider.ReconciliationResult = approvedPayment;

    _repository.ExceptionOnCompletePayment = expectedException;

    var invoiceId = _repository.Invoice.Id;

    // Primeira tentativa: pagamento aprovado, mas persistencia falha.
    var firstException =
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateService().PayAsync(invoiceId));

    Assert.Same(expectedException, firstException);

    Assert.Equal(1, _provider.Calls);
    Assert.Equal(1, _repository.CompletePaymentCalls);

    // Simula a fatura ainda em processamento.
    var processingInvoice =
        FakeInvoiceRepository.CreateInvoice(
            "PaymentProcessing",
            invoiceId,
            _repository.Invoice.CustomerId);

    _repository.InvoicesById[invoiceId] = processingInvoice;

    var lockId = Guid.NewGuid();

    _repository.Claims = new[]
    {
        new InvoiceReconciliationClaim(invoiceId, lockId)
    };

    _repository.CompletionSignal =
        new TaskCompletionSource<Guid>(
            TaskCreationOptions.RunContinuationsAsynchronously);

    var services = new ServiceCollection();

    services.AddScoped<IInvoiceRepository>(
        _ => _repository);

    services.AddScoped<IPaymentProvider>(
        _ => _provider);

    services.AddScoped<InvoicePaymentService>();

    using var serviceProvider = services.BuildServiceProvider();

    var worker = new InvoiceReconciliationWorker(
        serviceProvider.GetRequiredService<IServiceScopeFactory>(),
        NullLogger<InvoiceReconciliationWorker>.Instance);

    await worker.StartAsync(CancellationToken.None);

    try
    {
      var completedInvoiceId =
          await _repository.CompletionSignal.Task.WaitAsync(
              TimeSpan.FromSeconds(5));

      Assert.Equal(invoiceId, completedInvoiceId);

      // O provedor foi consultado para recuperar o pagamento existente.
      Assert.Equal(1, _provider.GetPaymentCalls);

      // Nao ocorreu uma segunda cobranca.
      Assert.Equal(1, _provider.Calls);

      // A segunda tentativa de persistencia foi concluida.
      Assert.Equal(2, _repository.CompletePaymentCalls);

      Assert.Equal(
          PaymentOutcome.Approved,
          _repository.LastOutcome);

      Assert.Equal(
          "external-persistence-001",
          _repository.LastExternalPaymentId);

      Assert.Equal(
          lockId,
          _repository.LastReconciliationLockId);
    }
    finally
    {
      await worker.StopAsync(CancellationToken.None);
    }
  }

  private sealed class FakePaymentProvider : IPaymentProvider
  {
    public int Calls { get; private set; }

    public PaymentRequest? LastRequest { get; private set; }

    public CancellationToken LastCancellationToken { get; private set; }

    public PaymentResult? ReconciliationResult { get; set; }

    public int GetPaymentCalls { get; private set; }

    public Exception? ExceptionToThrow { get; set; }

    public Exception? ExceptionAfterProcessing { get; set; }

    public CancellationToken LastGetPaymentCancellationToken { get; private set; }

    public Exception? ExceptionOnGetPayment { get; set; }

    public string? LastQueriedIdempotencyKey { get; private set; }

    public Dictionary<string, Exception> ExceptionsOnGetPayment { get; } =
    new();

    public PaymentResult Result { get; set; } =
        new(PaymentOutcome.Approved, "external-001", null);

    public Task<PaymentResult> ProcessPaymentAsync(
        PaymentRequest request,
        CancellationToken cancellationToken = default)
    {
      Calls++;
      LastRequest = request;
      LastCancellationToken = cancellationToken;

      if (ExceptionAfterProcessing is not null)
      {
        ReconciliationResult = Result;

        var exception = ExceptionAfterProcessing;
        ExceptionAfterProcessing = null;

        throw exception;
      }

      if (ExceptionToThrow is not null)
        throw ExceptionToThrow;

      return Task.FromResult(Result);
    }

    public Task<PaymentResult?> GetPaymentAsync(
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
      GetPaymentCalls++;
      LastQueriedIdempotencyKey = idempotencyKey;
      LastGetPaymentCancellationToken = cancellationToken;

      if (ExceptionsOnGetPayment.TryGetValue(
        idempotencyKey,
        out var exception))
      {
        throw exception;
      }

      if (ExceptionOnGetPayment is not null)
        throw ExceptionOnGetPayment;

      return Task.FromResult(ReconciliationResult);
    }
  }

  private sealed class FakeInvoiceRepository : IInvoiceRepository
  {
    public InvoiceDto Invoice { get; } =
        CreateInvoice("PaymentProcessing");

    public InvoiceDto? ExistingInvoice { get; set; } =
        CreateInvoice("PaymentPending");

    public InvoiceDto? StartPaymentResult { get; set; }

    public int StartPaymentCalls { get; private set; }

    public int GetByIdCalls { get; private set; }

    public int CompletePaymentCalls { get; private set; }

    public Exception? ExceptionOnCompletePayment { get; set; }

    public string? LastExternalPaymentId { get; private set; }

    public Guid? LastReconciliationLockId { get; private set; }

    public PaymentOutcome? LastOutcome { get; private set; }

    public CancellationToken LastCompletionToken { get; private set; }

    public CancellationToken LastStartPaymentToken { get; private set; }

    public CancellationToken LastGetByIdToken { get; private set; }

    public IReadOnlyList<InvoiceReconciliationClaim> Claims { get; set; } =
    Array.Empty<InvoiceReconciliationClaim>();

    public Dictionary<Guid, InvoiceDto> InvoicesById { get; } = new();

    public TaskCompletionSource<Guid>? CompletionSignal { get; set; }

    public FakeInvoiceRepository()
    {
      StartPaymentResult = Invoice;
    }

    public static InvoiceDto CreateInvoice(
        string status,
        Guid? invoiceId = null,
        Guid? customerId = null) =>
        new(
            invoiceId ?? Guid.NewGuid(),
            customerId ?? Guid.NewGuid(),
            new DateOnly(2026, 10, 1),
            new DateOnly(2026, 10, 31),
            12.50m,
            status,
            DateTimeOffset.UtcNow,
            null,
            Array.Empty<InvoiceItemDto>());

    public Task<IReadOnlyList<InvoiceReconciliationClaim>>
        ClaimInvoicesForReconciliationAsync(
            int batchSize,
            TimeSpan processingTimeout,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken = default) =>
        Task.FromResult(Claims);

    public Task<InvoiceDto> CreateAsync(
        CreateInvoiceCommand command,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<InvoiceDto> CreateSupplementaryAsync(
        CreateSupplementaryInvoiceCommand command,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<InvoiceDto>> GetAllAsync(
        Guid? customerId = null,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<InvoiceDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
      GetByIdCalls++;
      LastGetByIdToken = cancellationToken;

      return Task.FromResult(
    InvoicesById.TryGetValue(id, out var invoice)
        ? invoice
        : ExistingInvoice);
    }

    public Task<InvoiceDto?> StartPaymentAsync(
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
      StartPaymentCalls++;
      LastStartPaymentToken = cancellationToken;

      return Task.FromResult(StartPaymentResult);
    }

    public Task<InvoiceDto> CompletePaymentAsync(
        Guid invoiceId,
        PaymentOutcome outcome,
        CancellationToken cancellationToken = default,
        string? externalPaymentId = null,
        Guid? reconciliationLockId = null)
    {
      CompletePaymentCalls++;
      LastOutcome = outcome;
      LastCompletionToken = cancellationToken;
      LastExternalPaymentId = externalPaymentId;
      LastReconciliationLockId = reconciliationLockId;

      if (ExceptionOnCompletePayment is not null)
      {
        var exception = ExceptionOnCompletePayment;
        ExceptionOnCompletePayment = null;
        throw exception;
      }

      var status = outcome switch
      {
        PaymentOutcome.Approved => "Paid",
        PaymentOutcome.Rejected => "PaymentFailed",
        PaymentOutcome.Unknown => "PaymentUnknown",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
      };

      CompletionSignal?.TrySetResult(invoiceId);

      return Task.FromResult(
          CreateInvoice(status, invoiceId));
    }
  }
}
