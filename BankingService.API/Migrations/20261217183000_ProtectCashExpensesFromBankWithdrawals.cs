using BankingService.API.Data;
using BankingService.API.Services;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BankingService.API.Migrations
{
    [DbContext(typeof(BankingDbContext))]
    [Migration("20261217183000_ProtectCashExpensesFromBankWithdrawals")]
    public class ProtectCashExpensesFromBankWithdrawals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("SqlServer"))
            {
                migrationBuilder.Sql(CashExpenseBankingProtection.FunctionSql);
                migrationBuilder.Sql(CashExpenseBankingProtection.ConstraintSql);
            }
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("SqlServer"))
            {
                migrationBuilder.Sql("ALTER TABLE banking.PaymentBankingLinks DROP CONSTRAINT IF EXISTS CK_PaymentBankingLinks_CashExpenseRoute;");
                migrationBuilder.Sql("DROP FUNCTION IF EXISTS banking.CashExpenseBankLinkAllowed;");
            }
        }
    }
}
