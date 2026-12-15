using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SalesInvoiceService.API.Migrations
{
    /// <inheritdoc />
    public partial class AddBranchYearDocumentNumbering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "dbo");

            migrationBuilder.AddColumn<string>(
                name: "PaymentNumber",
                schema: "sales",
                table: "SalesInvoicePayments",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DocumentNumberCounters",
                schema: "dbo",
                columns: table => new
                {
                    ScopeKey = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    LastNumber = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentNumberCounters", x => x.ScopeKey);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoicePayments_PaymentNumber",
                schema: "sales",
                table: "SalesInvoicePayments",
                column: "PaymentNumber",
                unique: true,
                filter: "[PaymentNumber] IS NOT NULL");

            // Freeze the number displayed before this migration; issued records are never renumbered.
            migrationBuilder.Sql("""
                UPDATE payment
                SET PaymentNumber = N'PAY-' +
                    CASE WHEN CHARINDEX(N'-', invoice.InvoiceNumber) > 1
                        THEN LEFT(invoice.InvoiceNumber, CHARINDEX(N'-', invoice.InvoiceNumber) - 1) + N'-'
                        ELSE N'' END +
                    CASE WHEN payment.Id < 1000000
                        THEN RIGHT(N'000000' + CONVERT(nvarchar(20), payment.Id), 6)
                        ELSE CONVERT(nvarchar(20), payment.Id) END
                FROM sales.SalesInvoicePayments payment
                INNER JOIN sales.SalesInvoices invoice ON invoice.Id = payment.SalesInvoiceId
                WHERE payment.PaymentNumber IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentNumberCounters",
                schema: "dbo");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoicePayments_PaymentNumber",
                schema: "sales",
                table: "SalesInvoicePayments");

            migrationBuilder.DropColumn(
                name: "PaymentNumber",
                schema: "sales",
                table: "SalesInvoicePayments");
        }
    }
}
