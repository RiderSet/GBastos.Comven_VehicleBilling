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
      return Task.FromResult<CustomerDto?>(null);
    }

    public Task<IReadOnlyList<CustomerDto>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
      return Task.FromResult<IReadOnlyList<CustomerDto>>(
          Array.Empty<CustomerDto>());
    }

    public Task<CustomerBalanceDto?> GetBalanceAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
      return Task.FromResult<CustomerBalanceDto?>(null);
    }
  }
}
