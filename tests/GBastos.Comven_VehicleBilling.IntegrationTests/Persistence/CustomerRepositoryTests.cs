using Comven_VehicleBilling.Application.Customers;
using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Comven_VehicleBilling.IntegrationTests.Persistence;

[Collection("PostgreSQL integration tests")]
public sealed class CustomerRepositoryTests
{
  [Fact]
  public async Task CreateAsync_ShouldPersistCustomer_AndReturnCorrectDto()
  {
    var document = CreateUniqueDocument();

    await using var db = CreateDbContext();
    var repository = new CustomerRepository(db);

    var command = new CreateCustomerCommand(
        "Customer Repository Create",
        document,
        CreateUniqueEmail(),
        CustomerPlan.Prepaid);

    try
    {
      var result = await repository.CreateAsync(command);

      Assert.NotEqual(Guid.Empty, result.Id);
      Assert.Equal(command.Name, result.Name);
      Assert.Equal(command.Document, result.Document);
      Assert.Equal(command.Email, result.Email);
      Assert.Equal(command.Plan, result.Plan);

      var persisted = await db.Customers
          .AsNoTracking()
          .SingleOrDefaultAsync(customer => customer.Id == result.Id);

      Assert.NotNull(persisted);
      Assert.Equal(command.Name, persisted.Name);
      Assert.Equal(command.Document, persisted.Document);
      Assert.Equal(command.Email, persisted.Email);
      Assert.Equal(command.Plan, persisted.Plan);
      Assert.Equal(0m, persisted.Balance.Amount);
    }
    finally
    {
      await CleanupByDocumentAsync(document);
    }
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnCustomer_WhenCustomerExists()
  {
    var document = CreateUniqueDocument();
    var email = CreateUniqueEmail();
    var customerId = Guid.NewGuid();

    try
    {
      await CreateCustomerInDatabaseAsync(
          customerId,
          "Customer Repository GetById",
          document,
          email);

      await using var db = CreateDbContext();
      var repository = new CustomerRepository(db);

      var result = await repository.GetByIdAsync(customerId);

      Assert.NotNull(result);
      Assert.Equal(customerId, result.Id);
      Assert.Equal("Customer Repository GetById", result.Name);
      Assert.Equal(document, result.Document);
      Assert.Equal(email, result.Email);
      Assert.Equal(CustomerPlan.Prepaid, result.Plan);
    }
    finally
    {
      await CleanupByDocumentAsync(document);
    }
  }

  [Fact]
  public async Task GetByIdAsync_ShouldReturnNull_WhenCustomerDoesNotExist()
  {
    await using var db = CreateDbContext();
    var repository = new CustomerRepository(db);

    var result = await repository.GetByIdAsync(Guid.NewGuid());

    Assert.Null(result);
  }

  [Fact]
  public async Task GetAllAsync_ShouldReturnCustomers_OrderedByName()
  {
    var token = Guid.NewGuid().ToString("N");
    var documentA = CreateUniqueDocument();
    var documentB = CreateUniqueDocument();
    var customerAId = Guid.NewGuid();
    var customerBId = Guid.NewGuid();

    var nameA = $"ZZZ-Repository-{token}-A";
    var nameB = $"ZZZ-Repository-{token}-B";

    try
    {
      await CreateCustomerInDatabaseAsync(
          customerAId,
          nameA,
          documentA,
          CreateUniqueEmail());

      await CreateCustomerInDatabaseAsync(
          customerBId,
          nameB,
          documentB,
          CreateUniqueEmail());

      await using var db = CreateDbContext();
      var repository = new CustomerRepository(db);

      var result = await repository.GetAllAsync();

      var indexA = FindCustomerIndex(result, customerAId);
      var indexB = FindCustomerIndex(result, customerBId);

      Assert.True(indexA >= 0, "Customer A was not returned.");
      Assert.True(indexB >= 0, "Customer B was not returned.");
      Assert.True(
          indexA < indexB,
          "Customers were not returned in alphabetical order.");

      var customerA = result[indexA];
      var customerB = result[indexB];

      Assert.Equal(nameA, customerA.Name);
      Assert.Equal(nameB, customerB.Name);
    }
    finally
    {
      await CleanupByDocumentAsync(documentA);
      await CleanupByDocumentAsync(documentB);
    }
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldReturnBalance_WhenCustomerExists()
  {
    var document = CreateUniqueDocument();
    var email = CreateUniqueEmail();
    var customerId = Guid.NewGuid();

    try
    {
      await CreateCustomerInDatabaseAsync(
          customerId,
          "Customer Repository Balance",
          document,
          email,
          Money.Of(125.50m));

      await using var db = CreateDbContext();
      var repository = new CustomerRepository(db);

      var result = await repository.GetBalanceAsync(customerId);

      Assert.NotNull(result);
      Assert.Equal(customerId, result.CustomerId);
      Assert.Equal(125.50m, result.Balance);
      Assert.Equal("BRL", result.Currency);
    }
    finally
    {
      await CleanupByDocumentAsync(document);
    }
  }

  [Fact]
  public async Task GetBalanceAsync_ShouldReturnNull_WhenCustomerDoesNotExist()
  {
    await using var db = CreateDbContext();
    var repository = new CustomerRepository(db);

    var result = await repository.GetBalanceAsync(Guid.NewGuid());

    Assert.Null(result);
  }

  private static int FindCustomerIndex(
      IReadOnlyList<CustomerDto> customers,
      Guid customerId)
  {
    for (var index = 0; index < customers.Count; index++)
    {
      if (customers[index].Id == customerId)
        return index;
    }

    return -1;
  }

  private static async Task CreateCustomerInDatabaseAsync(
      Guid id,
      string name,
      string document,
      string email,
      Money? initialBalance = null)
  {
    await using var db = CreateDbContext();

    var customer = new Customer(
        id,
        name,
        CustomerPlan.Prepaid,
        initialBalance ?? Money.Zero,
        DateTimeOffset.UtcNow,
        document,
        email);

    await db.Customers.AddAsync(customer);
    await db.SaveChangesAsync();
  }

  private static async Task CleanupByDocumentAsync(string document)
  {
    await using var db = CreateDbContext();

    await db.Customers
        .Where(customer => customer.Document == document)
        .ExecuteDeleteAsync();
  }

  private static VehicleBillingDbContext CreateDbContext()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
      throw new InvalidOperationException(
          "Configure VEHICLE_BILLING_TEST_CONNECTION_STRING.");
    }

    var connection = new NpgsqlConnectionStringBuilder(
        connectionString);

    if (!string.Equals(
            connection.Database,
            "vehicle_billing_test",
            StringComparison.OrdinalIgnoreCase))
    {
      throw new InvalidOperationException(
          "Integration tests must use vehicle_billing_test.");
    }

    var options = new DbContextOptionsBuilder<VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    return new VehicleBillingDbContext(options);
  }

  private static string CreateUniqueDocument()
  {
    return $"T{Guid.NewGuid():N}"[..30];
  }

  private static string CreateUniqueEmail()
  {
    return $"customer-{Guid.NewGuid():N}@example.test";
  }
}
