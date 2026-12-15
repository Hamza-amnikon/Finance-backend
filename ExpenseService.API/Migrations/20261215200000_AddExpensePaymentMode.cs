using ExpenseService.API.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ExpenseService.API.Migrations
{
    [DbContext(typeof(ExpenseDbContext))]
    [Migration("20261215200000_AddExpensePaymentMode")]
    public class AddExpensePaymentMode : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF COL_LENGTH(N'expenses.Expenses', N'PaymentMode') IS NULL
                    ALTER TABLE expenses.Expenses ADD PaymentMode nvarchar(50) NOT NULL
                        CONSTRAINT DF_Expenses_PaymentMode DEFAULT N'';
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("PaymentMode", "Expenses", "expenses");
        }
    }
}
