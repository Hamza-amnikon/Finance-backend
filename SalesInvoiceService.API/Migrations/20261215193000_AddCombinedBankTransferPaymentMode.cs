using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SalesInvoiceService.API.Data;

namespace SalesInvoiceService.API.Migrations
{
    [DbContext(typeof(SalesInvoiceDbContext))]
    [Migration("20261215193000_AddCombinedBankTransferPaymentMode")]
    public class AddCombinedBankTransferPaymentMode : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF NOT EXISTS (SELECT 1 FROM sales.PaymentModes WHERE Name = 'NEFT/RTGS/IMPS')
                    INSERT INTO sales.PaymentModes (Name, IsActive) VALUES ('NEFT/RTGS/IMPS', 1);
                ELSE
                    UPDATE sales.PaymentModes SET IsActive = 1 WHERE Name = 'NEFT/RTGS/IMPS';
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Preserve the mode because recorded payments may reference it.
        }
    }
}
