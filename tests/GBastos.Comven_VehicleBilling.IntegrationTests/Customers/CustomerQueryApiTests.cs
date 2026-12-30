using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Comven_VehicleBilling.IntegrationTests.Customers;

[Collection("PostgreSQL integration tests")]
public sealed class CustomerQueryApiTests : IClassFixture<CustomerApiFactory>
{
  private readonly HttpClient _client;

  public CustomerQueryApiTests(CustomerApiFactory factory)
  {
    _client = factory.CreateClient();
  }

  [Fact]
  public async Task GetAll_ShouldReturnCustomers_WhenCustomersExist()
  {
    var customer = await CreateCustomerAsync();

    try
    {
      var response = await _client.GetAsync("/api/customers");

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);

      var json = await response.Content.ReadFromJsonAsync<JsonElement>();

      Assert.Equal(JsonValueKind.Array, json.ValueKind);

      var customerFound = json
          .EnumerateArray()
          .FirstOrDefault(item =>
              item.GetProperty("id").GetGuid() == customer.Id);

      Assert.NotEqual(default(JsonElement), customerFound);

      Assert.Equal(
          customer.Name,
          customerFound.GetProperty("name").GetString());

      Assert.Equal(
          customer.Document,
          customerFound.GetProperty("document").GetString());

      Assert.Equal(
          customer.Email,
          customerFound.GetProperty("email").GetString());

      Assert.Equal(
          "Prepaid",
          customerFound.GetProperty("plan").GetString());
    }
    finally
    {
      await DeleteCustomerAsync(customer.Document);
    }
  }

  [Fact]
  public async Task GetById_ShouldReturnCustomer_WhenCustomerExists()
  {
    var customer = await CreateCustomerAsync();

    try
    {
      var response = await _client.GetAsync(
          $"/api/customers/{customer.Id}");

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);

      var json = await response.Content.ReadFromJsonAsync<JsonElement>();

      Assert.Equal(customer.Id, json.GetProperty("id").GetGuid());

      Assert.Equal(
          customer.Name,
          json.GetProperty("name").GetString());

      Assert.Equal(
          customer.Document,
          json.GetProperty("document").GetString());

      Assert.Equal(
          customer.Email,
          json.GetProperty("email").GetString());

      Assert.Equal(
          "Prepaid",
          json.GetProperty("plan").GetString());
    }
    finally
    {
      await DeleteCustomerAsync(customer.Document);
    }
  }

  [Fact]
  public async Task GetById_ShouldReturnNotFound_WhenCustomerDoesNotExist()
  {
    var customerId = Guid.NewGuid();

    var response = await _client.GetAsync(
        $"/api/customers/{customerId}");

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task GetBalance_ShouldReturnBalance_WhenCustomerExists()
  {
    var customer = await CreateCustomerAsync();

    try
    {
      var response = await _client.GetAsync(
          $"/api/customers/{customer.Id}/balance");

      Assert.Equal(HttpStatusCode.OK, response.StatusCode);

      var json = await response.Content.ReadFromJsonAsync<JsonElement>();

      Assert.Equal(
          customer.Id,
          json.GetProperty("customerId").GetGuid());

      Assert.Equal(
          0m,
          json.GetProperty("balance").GetDecimal());

      Assert.Equal(
          "BRL",
          json.GetProperty("currency").GetString());
    }
    finally
    {
      await DeleteCustomerAsync(customer.Document);
    }
  }

  [Fact]
  public async Task GetBalance_ShouldReturnNotFound_WhenCustomerDoesNotExist()
  {
    var customerId = Guid.NewGuid();

    var response = await _client.GetAsync(
        $"/api/customers/{customerId}/balance");

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  private async Task<(Guid Id, string Name, string Document, string Email)>
      CreateCustomerAsync()
  {
    var uniqueId = Guid.NewGuid().ToString("N");

    var customer = new
    {
      name = $"Cliente Consulta {uniqueId}",
      document = NewDocument(),
      email = $"consulta.{uniqueId}@gmail.com",
      plan = "Prepaid"
    };

    var response = await _client.PostAsJsonAsync(
        "/api/customers",
        customer);

    Assert.Equal(HttpStatusCode.Created, response.StatusCode);

    var json = await response.Content.ReadFromJsonAsync<JsonElement>();

    var customerId = json.GetProperty("id").GetGuid();

    return (
        customerId,
        customer.name,
        customer.document,
        customer.email);
  }

  private static string NewDocument()
  {
    return "T" + Guid.NewGuid().ToString("N")[..20];
  }

  private static global::VehicleBillingDbContext CreateDbContext()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

    if (string.IsNullOrWhiteSpace(connectionString))
    {
      throw new InvalidOperationException(
          "A variável VEHICLE_BILLING_TEST_CONNECTION_STRING não foi configurada.");
    }

    var options =
        new DbContextOptionsBuilder<global::VehicleBillingDbContext>()
            .UseNpgsql(connectionString)
            .Options;

    return new global::VehicleBillingDbContext(options);
  }

  private static async Task DeleteCustomerAsync(string document)
  {
    await using var dbContext = CreateDbContext();

    var customer = await dbContext.Customers
        .FirstOrDefaultAsync(item => item.Document == document);

    if (customer is null)
    {
      return;
    }

    dbContext.Customers.Remove(customer);

    await dbContext.SaveChangesAsync();
  }

}
