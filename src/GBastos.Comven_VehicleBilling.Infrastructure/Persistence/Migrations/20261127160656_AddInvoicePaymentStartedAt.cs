using Microsoft.EntityFrameworkCore.Migrations;

namespace Comven_VehicleBilling.Infrastructure.Persistence.Migrations;

public partial class AddInvoicePaymentStartedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "payment_started_at",
            table: "invoices",
            type: "timestamp with time zone",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "payment_started_at",
            table: "invoices");
    }
}
