using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Comven_VehicleBilling.IntegrationTests.Customers;

[Collection("PostgreSQL integration tests")]
public sealed class CustomerEmailValidationApiTests
    : IClassFixture<CustomerApiFactory>
{
  private readonly HttpClient _client;
  private readonly CustomerApiFactory _factory;

  public CustomerEmailValidationApiTests(CustomerApiFactory factory)
  {
    _factory = factory;
    _client = factory.CreateClient();
  }

  [Fact]
  public async Task PostCustomer_WithValidEmail_ReturnsCreatedAndPersistsCustomer()
  {
    var document = NewDocument();
    var email = $"api-test-{Guid.NewGuid():N}@example.com";

    try
    {
      var response = await _client.PostAsJsonAsync(
          "/api/customers",
          new
          {
            name = "Integration Test Customer",
            document,
            email,
            plan = "Prepaid"
          });

      Assert.Equal(HttpStatusCode.Created, response.StatusCode);

      using var body = JsonDocument.Parse(
          await response.Content.ReadAsStringAsync());

      var customerId = body.RootElement
          .GetProperty("id")
          .GetGuid();

      await using var db = CreateDbContext();

      using var apiScope = _factory.Services.CreateScope();

      await using var apiDb = apiScope.ServiceProvider
          .GetRequiredService<global::VehicleBillingDbContext>();

      var apiDatabase = apiDb.Database.GetDbConnection().Database;
      var testDatabase = db.Database.GetDbConnection().Database;

      var customerByDocument = await db.Customers
          .AsNoTracking()
          .SingleOrDefaultAsync(c => c.Document == document);

      Assert.True(
          string.Equals(apiDatabase, testDatabase, StringComparison.OrdinalIgnoreCase),
          $"Bancos diferentes: API={apiDatabase}; Teste={testDatabase}");

      Assert.True(
          customerByDocument is not null,
          $"Cliente não encontrado por documento. API DB={apiDatabase}; Teste DB={testDatabase}; ID retornado={customerId}; Documento={document}");

      var customer = await db.Customers
          .AsNoTracking()
          .SingleOrDefaultAsync(c => c.Id == customerId);

      Assert.NotNull(customer);
      Assert.Equal(document, customer.Document);
      Assert.Equal(email, customer.Email);
    }
    finally
    {
      await DeleteCustomerAsync(document);
    }
  }

  [Theory]
  [InlineData("not-an-email")]
  [InlineData("invalid@")]
  [InlineData("@example.com")]
  [InlineData("user name@example.com")]
  public async Task PostCustomer_WithInvalidEmail_ReturnsBadRequestAndDoesNotPersist(
      string email)
  {
    var document = NewDocument();

    try
    {
      var response = await _client.PostAsJsonAsync(
          "/api/customers",
          new
          {
            name = "Invalid Email Customer",
            document,
            email,
            plan = "Prepaid"
          });

      Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

      await using var db = CreateDbContext();

      var exists = await db.Customers
          .AnyAsync(c => c.Document == document);

      Assert.False(exists);
    }
    finally
    {
      await DeleteCustomerAsync(document);
    }
  }

  [Fact]
  public async Task PostCustomer_WithEmptyEmail_ReturnsBadRequestAndDoesNotPersist()
  {
    var document = NewDocument();

    try
    {
      var response = await _client.PostAsJsonAsync(
          "/api/customers",
          new
          {
            name = "Empty Email Customer",
            document,
            email = "",
            plan = "Prepaid"
          });

      Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

      await using var db = CreateDbContext();

      var exists = await db.Customers
          .AnyAsync(c => c.Document == document);

      Assert.False(exists);
    }
    finally
    {
      await DeleteCustomerAsync(document);
    }
  }

  [Fact]
  public async Task PostCustomer_WithoutEmail_ReturnsBadRequestAndDoesNotPersist()
  {
    var document = NewDocument();

    try
    {
      var json = JsonSerializer.Serialize(new
      {
        name = "Missing Email Customer",
        document,
        plan = "Prepaid"
      });

      using var content = new StringContent(
          json,
          Encoding.UTF8,
          "application/json");

      var response = await _client.PostAsync(
          "/api/customers",
          content);

      Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

      await using var db = CreateDbContext();

      var exists = await db.Customers
          .AnyAsync(c => c.Document == document);

      Assert.False(exists);
    }
    finally
    {
      await DeleteCustomerAsync(document);
    }
  }

  private static string NewDocument()
      => "T" + Guid.NewGuid().ToString("N")[..20];

  private static global::VehicleBillingDbContext CreateDbContext()
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING")
        ?? throw new InvalidOperationException(
            "Connection string do banco de testes não encontrada.");

    var options = new DbContextOptionsBuilder<
        global::VehicleBillingDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    return new global::VehicleBillingDbContext(options);
  }

  private static async Task DeleteCustomerAsync(string document)
  {
    await using var db = CreateDbContext();

    var customer = await db.Customers
        .SingleOrDefaultAsync(c => c.Document == document);

    if (customer is not null)
    {
      db.Customers.Remove(customer);
      await db.SaveChangesAsync();
    }
  }
}

public sealed class CustomerApiFactory : WebApplicationFactory<global::Program>
{
  protected override void ConfigureWebHost(IWebHostBuilder builder)
  {
    var connectionString =
        Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING")
        ?? throw new InvalidOperationException(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING não foi definida.");

    builder.ConfigureTestServices(services =>
    {
      services.RemoveAll<
          DbContextOptions<global::VehicleBillingDbContext>>();

      services.RemoveAll<
          global::VehicleBillingDbContext>();

      services.RemoveAll<
          IDbContextFactory<global::VehicleBillingDbContext>>();

      services.AddDbContextFactory<
          global::VehicleBillingDbContext>(options =>
              options.UseNpgsql(connectionString));
    });
  }
}
