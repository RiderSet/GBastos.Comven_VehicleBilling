using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Comven_VehicleBilling.Domain.Entities;
using Comven_VehicleBilling.Domain.Enums;
using Comven_VehicleBilling.Domain.ValueObjects;
using Comven_VehicleBilling.IntegrationTests.Customers;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Comven_VehicleBilling.IntegrationTests.Invoices;

[Collection("PostgreSQL integration tests")]
public sealed class InvoiceApiTests : IClassFixture<CustomerApiFactory>
{
    private readonly HttpClient _client;

    public InvoiceApiTests(CustomerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetById_ShouldReturnOk_WhenInvoiceExists()
    {
        // Arrange
        var customerId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var operationId = Guid.NewGuid();

        await using (var db = CreateDbContext())
        {
            var customer = new Customer(
                customerId,
                $"Invoice API Test {customerId:N}",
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

        try
        {
            // Act
            var response = await _client.GetAsync(
                $"/api/invoices/{invoiceId}");

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var content = await response.Content.ReadAsStringAsync();

            using var document = JsonDocument.Parse(content);

            var root = document.RootElement;

            Assert.Equal(
                invoiceId,
                root.GetProperty("id").GetGuid());

            Assert.Equal(
                customerId,
                root.GetProperty("customerId").GetGuid());

            Assert.Equal(
                12.50m,
                root.GetProperty("amount").GetDecimal());

            var items = root.GetProperty("items");

            Assert.Equal(JsonValueKind.Array, items.ValueKind);
            Assert.Single(items.EnumerateArray());

            var item = items[0];

            Assert.Equal(
                operationId,
                item.GetProperty("operationId").GetGuid());

            Assert.Equal(
                12.50m,
                item.GetProperty("amount").GetDecimal());
        }
        finally
        {
            await CleanupTestDataAsync(
                customerId,
                invoiceId,
                operationId);
        }
    }

    [Fact]
    public async Task GetById_ShouldReturnBadRequest_WhenInvoiceIdIsEmpty()
    {
        // Act
        var response = await _client.GetAsync(
            $"/api/invoices/{Guid.Empty}");

        // Assert
        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);
    }

    [Fact]
    public async Task GetById_ShouldReturnNotFound_WhenInvoiceDoesNotExist()
    {
        // Arrange
        var invoiceId = Guid.NewGuid();

        // Act
        var response = await _client.GetAsync(
            $"/api/invoices/{invoiceId}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetAll_ShouldReturnOk_WhenNoCustomerFilterIsProvided()
    {
        // Act
        var response = await _client.GetAsync("/api/invoices/");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var content = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(content);

        Assert.Equal(
            JsonValueKind.Array,
            document.RootElement.ValueKind);
    }

    [Fact]
    public async Task GetAll_ShouldReturnBadRequest_WhenCustomerIdIsEmpty()
    {
        // Arrange
        var emptyCustomerId = Guid.Empty;

        // Act
        var response = await _client.GetAsync(
            $"/api/invoices/?customerId={emptyCustomerId}");

        // Assert
        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);
    }

    [Fact]
    public async Task CreateInvoice_ShouldReturnBadRequest_WhenCustomerIdIsEmpty()
    {
        // Arrange
        var request = new
        {
            CustomerId = Guid.Empty,
            ReferenceDate = new DateOnly(2026, 10, 15)
        };

        // Act
        var response = await _client.PostAsJsonAsync(
            "/api/invoices/",
            request);

        // Assert
        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);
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

    private static async Task CleanupTestDataAsync(
        Guid customerId,
        Guid invoiceId,
        Guid operationId)
    {
        await using var db = CreateDbContext();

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
}
