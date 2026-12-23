using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Migrations
{
    [DbContext(typeof(SalesInvoiceDbContext))]
    [Migration("20261217170000_AddInvoiceEmailSentAt")]
    public class AddInvoiceEmailSentAt : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF COL_LENGTH(N'sales.SalesInvoices', N'EmailSentAtUtc') IS NULL
                    ALTER TABLE sales.SalesInvoices ADD EmailSentAtUtc datetime2 NULL;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("EmailSentAtUtc", "SalesInvoices", "sales");
        }
    }
}
