using BankingService.API.Data;
using Microsoft.EntityFrameworkCore;

namespace BankingService.API.Services
{
    public static class CashExpenseBankingProtection
    {
        // A CHECK constraint also protects writes from older workers, while
        // retaining compatibility with EF's existing OUTPUT-based SQL.
        public const string FunctionSql = """
            CREATE OR ALTER FUNCTION banking.CashExpenseBankLinkAllowed
            (
                @source nvarchar(20), @expenseId int, @bankTransactionId int,
                @reversalTransactionId int, @state nvarchar(20)
            )
            RETURNS bit
            AS
            BEGIN
                IF @source <> 'Expense' OR @bankTransactionId IS NULL RETURN 1;
                IF @reversalTransactionId IS NOT NULL AND @state = 'Reversed' RETURN 1;
                IF EXISTS (SELECT 1 FROM expenses.Expenses
                    WHERE Id=@expenseId AND UPPER(LTRIM(RTRIM(PaymentMode)))='CASH') RETURN 0;
                RETURN 1;
            END;
            """;

        public const string ConstraintSql = """
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                WHERE name='CK_PaymentBankingLinks_CashExpenseRoute' AND parent_object_id=OBJECT_ID('banking.PaymentBankingLinks'))
                ALTER TABLE banking.PaymentBankingLinks WITH NOCHECK
                ADD CONSTRAINT CK_PaymentBankingLinks_CashExpenseRoute CHECK (
                    banking.CashExpenseBankLinkAllowed(Source,SourcePaymentId,BankTransactionId,ReversalTransactionId,State)=1);
            """;

        public static async Task InstallAsync(BankingDbContext context, CancellationToken cancellationToken)
        {
            await context.Database.ExecuteSqlRawAsync(FunctionSql, cancellationToken);
            await context.Database.ExecuteSqlRawAsync(ConstraintSql, cancellationToken);
        }
    }
}
