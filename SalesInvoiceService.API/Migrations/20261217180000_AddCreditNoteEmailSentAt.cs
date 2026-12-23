using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Migrations
{
    [DbContext(typeof(SalesInvoiceDbContext))]
    [Migration("20261217180000_AddCreditNoteEmailSentAt")]
    public class AddCreditNoteEmailSentAt : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF COL_LENGTH(N'sales.SalesCreditNotes', N'EmailSentAtUtc') IS NULL
                    ALTER TABLE sales.SalesCreditNotes ADD EmailSentAtUtc datetime2 NULL;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("EmailSentAtUtc", "SalesCreditNotes", "sales");
        }
    }
}
