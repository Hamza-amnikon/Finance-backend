using ExpenseService.API.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ExpenseService.API.Migrations
{
    [DbContext(typeof(ExpenseDbContext))]
    [Migration("20261215203000_AddExpenseClaimPaymentMode")]
    public class AddExpenseClaimPaymentMode : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF COL_LENGTH(N'expenses.ExpenseClaims', N'PaymentMode') IS NULL
                    ALTER TABLE expenses.ExpenseClaims ADD PaymentMode nvarchar(50) NOT NULL
                        CONSTRAINT DF_ExpenseClaims_PaymentMode DEFAULT N'';
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("PaymentMode", "ExpenseClaims", "expenses");
        }
    }
}
