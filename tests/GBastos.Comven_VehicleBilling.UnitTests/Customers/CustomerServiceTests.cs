using Comven_VehicleBilling.Application.Abstractions.Persistence;
using Comven_VehicleBilling.Application.Customers;
using Comven_VehicleBilling.Domain.Enums;

namespace Comven_VehicleBilling.UnitTests.Customers;

public sealed class CustomerServiceTests
{
  private readonly FakeCustomerRepository _repository;
  private readonly CustomerService _service;

  public CustomerServiceTests()
  {
    _repository = new FakeCustomerRepository();
    _service = new CustomerService(_repository);
  }

  [Theory]
  [InlineData("usuario@gmail.com")]
  [InlineData("nome.sobrenome@empresa.com.br")]
  [InlineData("usuario+teste@empresa.com")]
  public async Task CreateAsync_ShouldAcceptValidEmail(string email)
  {
    var command = CreateCommand(email);

    var result = await _service.CreateAsync(command);

    Assert.Equal(_repository.Customer.Id, result.Id);
    Assert.Equal(command, _repository.LastCommand);
    Assert.Equal(1, _repository.CreateCalls);
  }

  [Fact]
  public async Task CreateAsync_ShouldTrimEmailBeforePersisting()
  {
    var command = CreateCommand(" usuario@gmail.com ");

    await _service.CreateAsync(command);

    Assert.Equal(
        "usuario@gmail.com",
        _repository.LastCommand?.Email);

    Assert.Equal(1, _repository.CreateCalls);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData("abc")]
  [InlineData("teste@")]
  [InlineData("@gmail.com")]
  [InlineData("teste gmail.com")]
  [InlineData("Nome <usuario@gmail.com>")]
  public async Task CreateAsync_ShouldRejectInvalidEmail(string? email)
  {
    var command = CreateCommand(email!);

    await Assert.ThrowsAsync<ArgumentException>(
        () => _service.CreateAsync(command));

    Assert.Equal(0, _repository.CreateCalls);
  }

  [Fact]
  public async Task CreateAsync_ShouldRejectNullCommand()
  {
    await Assert.ThrowsAsync<ArgumentNullException>(
        () => _service.CreateAsync(null!));

    Assert.Equal(0, _repository.CreateCalls);
  }

  [Fact]
  public async Task CreateAsync_ShouldRejectEmptyName()
  {
    var command = CreateCommand("usuario@gmail.com") with
    {
      Name = " "
    };

    await Assert.ThrowsAsync<ArgumentException>(
        () => _service.CreateAsync(command));

    Assert.Equal(0, _repository.CreateCalls);
  }

  [Fact]
  public async Task CreateAsync_ShouldRejectEmptyDocument()
  {
    var command = CreateCommand("usuario@gmail.com") with
    {
      Document = ""
    };

    await Assert.ThrowsAsync<ArgumentException>(
        () => _service.CreateAsync(command));

    Assert.Equal(0, _repository.CreateCalls);
  }

  [Fact]
  public async Task CreateAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();

    var token = cancellation.Token;

    await _service.CreateAsync(
        CreateCommand("usuario@gmail.com"),
        token);

    Assert.Equal(
        token,
        _repository.LastCancellationToken);
  }

  private static CreateCustomerCommand CreateCommand(
      string email)
  {
    return new CreateCustomerCommand(
        "Cliente Teste",
        "12345678901",
        email,
        CustomerPlan.Prepaid);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnCustomer_WhenCustomerExists()
  {
    var customerId = _repository.Customer.Id;
    _repository.GetByIdResult = _repository.Customer;

    var result = await _service.GetByIdAsync(customerId);

    Assert.Equal(_repository.Customer, result);
    Assert.Equal(1, _repository.GetByIdCalls);
    Assert.Equal(customerId, _repository.LastGetByIdId);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnNull_WhenCustomerDoesNotExist()
  {
    var customerId = Guid.NewGuid();

    var result = await _service.GetByIdAsync(customerId);

    Assert.Null(result);
    Assert.Equal(1, _repository.GetByIdCalls);
    Assert.Equal(customerId, _repository.LastGetByIdId);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldRejectEmptyId()
  {
    await Assert.ThrowsAsync<ArgumentException>(
        () => _service.GetByIdAsync(Guid.Empty));

    Assert.Equal(0, _repository.GetByIdCalls);
  }

  [Fact]
  public async Task GetByIdAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();
    var token = cancellation.Token;

    await _service.GetByIdAsync(
        _repository.Customer.Id,
        token);

    Assert.Equal(
        token,
        _repository.LastGetByIdCancellationToken);
  }

  [Fact]
  public async Task GetAllAsync_ShouldReturnCustomers()
  {
    IReadOnlyList<CustomerDto> expected =
    [
        _repository.Customer,
        new CustomerDto(
            Guid.NewGuid(),
            "Outro Cliente",
            "98765432100",
            "outro@gmail.com",
            CustomerPlan.Postpaid)
    ];

    _repository.GetAllResult = expected;

    var result = await _service.GetAllAsync();

    Assert.Equal(expected, result);
    Assert.Equal(1, _repository.GetAllCalls);
  }

  [Fact]
  public async Task GetAllAsync_ShouldReturnEmptyList_WhenNoCustomersExist()
  {
    _repository.GetAllResult = Array.Empty<CustomerDto>();

    var result = await _service.GetAllAsync();

    Assert.Empty(result);
    Assert.Equal(1, _repository.GetAllCalls);
  }

  [Fact]
  public async Task GetAllAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();
    var token = cancellation.Token;

    await _service.GetAllAsync(token);

    Assert.Equal(
        token,
        _repository.LastGetAllCancellationToken);
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldReturnBalance_WhenCustomerExists()
  {
    var customerId = Guid.NewGuid();

    var expected = new CustomerBalanceDto(
        customerId,
        125.50m,
        "BRL");

    _repository.GetBalanceResult = expected;

    var result = await _service.GetBalanceAsync(customerId);

    Assert.Equal(expected, result);
    Assert.Equal(1, _repository.GetBalanceCalls);
    Assert.Equal(customerId, _repository.LastGetBalanceCustomerId);
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldReturnNull_WhenCustomerDoesNotExist()
  {
    var customerId = Guid.NewGuid();

    var result = await _service.GetBalanceAsync(customerId);

    Assert.Null(result);
    Assert.Equal(1, _repository.GetBalanceCalls);
    Assert.Equal(customerId, _repository.LastGetBalanceCustomerId);
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldRejectEmptyCustomerId()
  {
    await Assert.ThrowsAsync<ArgumentException>(
        () => _service.GetBalanceAsync(Guid.Empty));

    Assert.Equal(0, _repository.GetBalanceCalls);
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldForwardCancellationToken()
  {
    using var cancellation = new CancellationTokenSource();
    var token = cancellation.Token;

    await _service.GetBalanceAsync(
        Guid.NewGuid(),
        token);

    Assert.Equal(
        token,
        _repository.LastGetBalanceCancellationToken);
  }


  private sealed class FakeCustomerRepository : ICustomerRepository
  {
    public CustomerDto Customer { get; } = new(
        Guid.NewGuid(),
        "Cliente Teste",
        "12345678901",
        "usuario@gmail.com",
        CustomerPlan.Prepaid);

    public CreateCustomerCommand? LastCommand { get; private set; }

    public CancellationToken LastCancellationToken { get; private set; }

    public int CreateCalls { get; private set; }

    public CustomerDto? GetByIdResult { get; set; }

    public IReadOnlyList<CustomerDto> GetAllResult { get; set; }
        = Array.Empty<CustomerDto>();

    public CustomerBalanceDto? GetBalanceResult { get; set; }

    public int GetByIdCalls { get; private set; }

    public int GetAllCalls { get; private set; }

    public int GetBalanceCalls { get; private set; }

    public Guid LastGetByIdId { get; private set; }

    public Guid LastGetBalanceCustomerId { get; private set; }

    public CancellationToken LastGetByIdCancellationToken { get; private set; }

    public CancellationToken LastGetAllCancellationToken { get; private set; }

    public CancellationToken LastGetBalanceCancellationToken { get; private set; }

    public Task<CustomerDto> CreateAsync(
        CreateCustomerCommand command,
        CancellationToken cancellationToken = default)
    {
      CreateCalls++;
      LastCommand = command;
      LastCancellationToken = cancellationToken;

      return Task.FromResult(Customer);
    }

    public Task<CustomerDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
      GetByIdCalls++;
      LastGetByIdId = id;
      LastGetByIdCancellationToken = cancellationToken;

      return Task.FromResult(GetByIdResult);
    }

    public Task<IReadOnlyList<CustomerDto>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
      GetAllCalls++;
      LastGetAllCancellationToken = cancellationToken;

      return Task.FromResult(GetAllResult);
    }

    public Task<CustomerBalanceDto?> GetBalanceAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
      GetBalanceCalls++;
      LastGetBalanceCustomerId = customerId;
      LastGetBalanceCancellationToken = cancellationToken;

      return Task.FromResult(GetBalanceResult);
    }
  }
}
