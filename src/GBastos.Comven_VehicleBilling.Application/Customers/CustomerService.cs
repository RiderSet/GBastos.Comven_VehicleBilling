using Comven_VehicleBilling.Application.Abstractions.Persistence;
using System.Net.Mail;

namespace Comven_VehicleBilling.Application.Customers;

public sealed class CustomerService
{
  private readonly ICustomerRepository _repository;

  public CustomerService(ICustomerRepository repository)
  {
    _repository = repository
        ?? throw new ArgumentNullException(nameof(repository));
  }

  public async Task<CustomerDto> CreateAsync(
      CreateCustomerCommand command,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(command);

    if (string.IsNullOrWhiteSpace(command.Name))
    {
      throw new ArgumentException(
          "O nome do cliente é obrigatório.",
          nameof(command));
    }

    if (string.IsNullOrWhiteSpace(command.Document))
    {
      throw new ArgumentException(
          "O documento do cliente é obrigatório.",
          nameof(command));
    }

    if (string.IsNullOrWhiteSpace(command.Email))
    {
      throw new ArgumentException(
          "O e-mail informado é inválido.",
          nameof(command));
    }

    var normalizedEmail = command.Email.Trim();

    if (!IsValidEmail(normalizedEmail))
    {
      throw new ArgumentException(
          "O e-mail informado é inválido.",
          nameof(command));
    }

    var normalizedCommand = command with
    {
      Email = normalizedEmail
    };

    return await _repository.CreateAsync(
        normalizedCommand,
        cancellationToken);
  }

  private static bool IsValidEmail(string? email)
  {
    if (string.IsNullOrWhiteSpace(email))
      return false;

    var normalizedEmail = email.Trim();

    return MailAddress.TryCreate(
               normalizedEmail,
               out var address)
           && string.Equals(
               address.Address,
               normalizedEmail,
               StringComparison.OrdinalIgnoreCase);
  }

  public async Task<CustomerDto?> GetByIdAsync(
      Guid id,
      CancellationToken cancellationToken = default)
  {
    if (id == Guid.Empty)
      throw new ArgumentException(
          "O identificador do cliente é inválido.",
          nameof(id));

    return await _repository.GetByIdAsync(
        id,
        cancellationToken);
  }

  public Task<IReadOnlyList<CustomerDto>> GetAllAsync(
      CancellationToken cancellationToken = default)
  {
    return _repository.GetAllAsync(cancellationToken);
  }

  public async Task<CustomerBalanceDto?> GetBalanceAsync(
      Guid customerId,
      CancellationToken cancellationToken = default)
  {
    if (customerId == Guid.Empty)
      throw new ArgumentException(
          "O identificador do cliente é inválido.",
          nameof(customerId));

    return await _repository.GetBalanceAsync(
        customerId,
        cancellationToken);
  }
}
