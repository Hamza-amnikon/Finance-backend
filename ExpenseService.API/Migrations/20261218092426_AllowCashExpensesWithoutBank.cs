using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExpenseService.API.Migrations
{
    /// <inheritdoc />
    public partial class AllowCashExpensesWithoutBank : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Expense_Account",
                schema: "expenses",
                table: "Expenses");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expense_Account",
                schema: "expenses",
                table: "Expenses",
                sql: "[Status] <> 'Recorded' OR [PaymentMode] = 'Cash' OR [BankAccountId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Expense_Account",
                schema: "expenses",
                table: "Expenses");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expense_Account",
                schema: "expenses",
                table: "Expenses",
                sql: "[Status] <> 'Recorded' OR [BankAccountId] IS NOT NULL");
        }
    }
}
