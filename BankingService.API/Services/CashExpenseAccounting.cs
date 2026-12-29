using System.ComponentModel.DataAnnotations;
using System.Globalization;
using BankingService.API.Data;
using BankingService.API.Models;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Auditing;

namespace BankingService.API.Services
{
    internal static class CashExpenseAccounting
    {
        // Runs inside the worker's serializable transaction and Expense.<id> lock.
        public static async Task PostAsync(
            BankingDbContext context,
            PaymentBankingSource payment,
            PaymentBankingLink link,
            DateTime now,
            bool correctBankWithdrawal,
            CancellationToken cancellationToken)
        {
            var sourceId = payment.Id.ToString(CultureInfo.InvariantCulture);
            var journal = await FindJournalAsync(context, payment.CompanyId, sourceId, cancellationToken);
            if (link.BankTransactionId.HasValue && !link.ReversalTransactionId.HasValue)
            {
                if (!correctBankWithdrawal)
                {
                    link.State = "NeedsReview";
                    link.Message = "Cash expense has an existing bank withdrawal. Review and reverse it before cash posting.";
                    return;
                }
                if (journal != null || link.AccountingJournalEntryId.HasValue)
                {
                    throw new ValidationException("Review the existing expense journal before correcting its bank route.");
                }
                await ReverseBankAsync(context, payment, link, now, cancellationToken);
            }

            if (payment.Status == "Voided")
            {
                if (journal != null)
                {
                    await ReverseJournalAsync(context, payment, journal, now, cancellationToken);
                    link.AccountingJournalEntryId = journal.Id;
                    link.AccountingState = "Reversed";
                }
                else
                {
                    link.AccountingState = "Cancelled";
                }
                link.State = link.ReversalTransactionId.HasValue ? "Reversed" : "NoBank";
                link.Message = "Cash expense voided; no bank movement.";
                return;
            }
            if (payment.Status != "Recorded")
            {
                throw new ValidationException("Only recorded cash expenses can be posted.");
            }
            var cash = await context.AccountingAccounts.SingleOrDefaultAsync(
                row => row.CompanyId == payment.CompanyId && row.SystemKey == "CASH_ON_HAND",
                cancellationToken);
            ValidateAccount(cash, "Asset", "Cash on Hand");
            if (journal == null)
            {
                var detail = await context.Database.SqlQuery<CashExpenseDetail>($"""
                    SELECT e.Category,e.Rate,e.RateBaseCurrency,e.RateQuoteCurrency,c.Currency AS CompanyCurrency
                    FROM expenses.Expenses e JOIN expenses.Companies c ON c.Id=e.CompanyId
                    WHERE e.Id={payment.Id} AND e.CompanyId={payment.CompanyId}
                    """).SingleAsync(cancellationToken);
                var rate = payment.Currency == detail.CompanyCurrency
                    ? 1m
                    : detail.RateBaseCurrency == payment.Currency && detail.RateQuoteCurrency == detail.CompanyCurrency
                        ? detail.Rate
                        : detail.RateQuoteCurrency == payment.Currency && detail.RateBaseCurrency == detail.CompanyCurrency && detail.Rate > 0
                            ? 1m / detail.Rate
                            : 0m;
                rate = decimal.Round(rate, 8, MidpointRounding.AwayFromZero);
                var baseAmount = decimal.Round(payment.Amount * rate, 2, MidpointRounding.AwayFromZero);
                if (payment.Amount <= 0 || rate <= 0 || baseAmount <= 0)
                {
                    throw new ValidationException("A valid saved rate to the company currency is required for this cash expense.");
                }
                var categoryAccounts = await context.AccountingAccounts.Where(
                    row => row.CompanyId == payment.CompanyId && row.Name == detail.Category &&
                        row.Type == "Expense" && row.IsActive && row.IsPostingAccount && !row.IsControlAccount)
                    .ToListAsync(cancellationToken);
                var expense = categoryAccounts.Count == 1
                    ? categoryAccounts[0]
                    : await GeneralExpenseAsync(context, payment.CompanyId, now, cancellationToken);
                ValidateAccount(expense, "Expense", "General Expenses");
                var branches = await context.Database.SqlQuery<string>($"""
                    SELECT Name AS Value FROM amnikon.Branches
                    WHERE AccountingCompanyId={payment.CompanyId} AND IsActive=1
                    """).ToListAsync(cancellationToken);
                var branch = branches.Count == 1 ? branches[0] : "";
                var number = "EXP-" + payment.Id;
                var description = $"Cash expense {number} · {payment.PartyName}";
                var entryNumber = "EXP-CASH-" + payment.Id;
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO accounting.JournalEntries
                        (CompanyId,EntryNumber,EntryDate,Branch,Currency,ExchangeRate,Narration,Reference,
                         Source,SourceDocumentId,SourceDocumentNumber,Status,TotalDebit,TotalCredit,CreatedDate,PostedDate)
                    VALUES ({payment.CompanyId},{entryNumber},{payment.PaymentDate},{branch},{payment.Currency},{rate},
                        {description},{payment.Reference},'Expense',{sourceId},{number},'Posted',{payment.Amount},{payment.Amount},{now},{now});
                    DECLARE @entry int=CONVERT(int,SCOPE_IDENTITY());
                    INSERT INTO accounting.JournalEntryLines
                        (JournalEntryId,CompanyId,LineNumber,AccountId,Description,DebitAmount,CreditAmount,BaseDebitAmount,BaseCreditAmount)
                    VALUES (@entry,{payment.CompanyId},1,{expense.Id},{description},{payment.Amount},0,{baseAmount},0),
                           (@entry,{payment.CompanyId},2,{cash!.Id},{description},0,{payment.Amount},0,{baseAmount});
                    """, cancellationToken);
                journal = await FindJournalAsync(context, payment.CompanyId, sourceId, cancellationToken)
                    ?? throw new InvalidOperationException("Cash expense journal was not saved.");
                await FinanceAudit.WriteAsync(context, "CashExpenseJournal", sourceId, "Created", null,
                    new Dictionary<string, object?> { ["CompanyId"] = payment.CompanyId, ["JournalEntryId"] = journal.Id, ["Amount"] = payment.Amount, ["Currency"] = payment.Currency, ["DebitAccountId"] = expense.Id, ["CreditAccountId"] = cash.Id }, cancellationToken);
            }
            var cashCredit = await context.Database.SqlQuery<decimal>($"""
                SELECT COALESCE(SUM(CreditAmount-DebitAmount),0) AS Value
                FROM accounting.JournalEntryLines
                WHERE JournalEntryId={journal.Id} AND CompanyId={payment.CompanyId} AND AccountId={cash!.Id}
                """).SingleAsync(cancellationToken);
            if (journal.Status != "Posted" || journal.Currency != payment.Currency ||
                journal.TotalDebit != payment.Amount || journal.TotalCredit != payment.Amount || cashCredit != payment.Amount)
            {
                throw new ValidationException("The existing expense journal needs review; a duplicate will not be created.");
            }
            link.State = link.ReversalTransactionId.HasValue ? "Reversed" : "NoBank";
            link.Message = "Cash expense: Cash on Hand credited; no bank withdrawal.";
            link.AccountingJournalEntryId = journal.Id;
            link.AccountingState = "Posted";
            link.AccountingMessage = "";
        }

        private static Task<CashExpenseJournal?> FindJournalAsync(
            BankingDbContext context, int companyId, string sourceId, CancellationToken cancellationToken)
        {
            return context.Database.SqlQuery<CashExpenseJournal>($"""
                SELECT Id,Status,Currency,TotalDebit,TotalCredit FROM accounting.JournalEntries
                WHERE CompanyId={companyId} AND Source='Expense' AND SourceDocumentId={sourceId}
                """).SingleOrDefaultAsync(cancellationToken);
        }

        private static void ValidateAccount(BankingAccountingAccountLookup? account, string type, string label)
        {
            if (account == null || account.Type != type || !account.IsActive || !account.IsPostingAccount || account.IsControlAccount)
            {
                throw new ValidationException($"Configure an active {label} posting account for this company.");
            }
        }

        internal static async Task<BankingAccountingAccountLookup> GeneralExpenseAsync(
            BankingDbContext context, int companyId, DateTime now, CancellationToken cancellationToken)
        {
            await BankingPaymentLock.AcquireAsync(context, "CashExpenseAccounts." + companyId, cancellationToken);
            var account = await context.AccountingAccounts.SingleOrDefaultAsync(
                row => row.CompanyId == companyId && row.SystemKey == "GENERAL_EXPENSES", cancellationToken);
            if (account != null)
            {
                return account;
            }
            if (await context.AccountingAccounts.AnyAsync(row => row.CompanyId == companyId && row.Code == "5290", cancellationToken))
            {
                throw new ValidationException("Account 5290 is already in use. Configure a GENERAL_EXPENSES posting account.");
            }
            var parent = await context.AccountingAccounts.SingleOrDefaultAsync(
                row => row.CompanyId == companyId && row.Code == "5200" && row.Type == "Expense" && row.IsActive && !row.IsPostingAccount,
                cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO accounting.Accounts
                    (CompanyId,Code,Name,Type,NormalBalance,ParentAccountId,IsPostingAccount,IsControlAccount,
                     IsSystemAccount,SystemKey,IsActive,Description,CreatedDate)
                VALUES ({companyId},'5290','General Expenses','Expense','Debit',{(parent == null ? (int?)null : parent.Id)},
                    1,0,1,'GENERAL_EXPENSES',1,'Recorded expenses without a matching category posting account',{now});
                """, cancellationToken);
            await FinanceAudit.WriteAsync(context, "Account", "GENERAL_EXPENSES:" + companyId, "Created", null,
                new Dictionary<string, object?> { ["CompanyId"] = companyId, ["Code"] = "5290", ["Name"] = "General Expenses" }, cancellationToken);
            return await context.AccountingAccounts.SingleAsync(
                row => row.CompanyId == companyId && row.SystemKey == "GENERAL_EXPENSES", cancellationToken);
        }

        private static async Task ReverseBankAsync(
            BankingDbContext context, PaymentBankingSource payment, PaymentBankingLink link,
            DateTime now, CancellationToken cancellationToken)
        {
            var original = await context.BankTransactions.SingleAsync(row => row.Id == link.BankTransactionId, cancellationToken);
            await BankingPaymentLock.AcquireAsync(context, "Account." + original.BankAccountId, cancellationToken);
            if (original.CompanyId != payment.CompanyId || original.Direction != BankTransactionDirection.MoneyOut ||
                original.Amount != payment.Amount || original.Currency != payment.Currency || original.Status != "Posted")
            {
                throw new ValidationException("The linked bank withdrawal does not match this cash expense.");
            }
            var date = DateOnly.FromDateTime(now);
            if (date < original.TransactionDate)
            {
                date = original.TransactionDate;
            }
            if (await context.BankReconciliations.AnyAsync(
                row => row.BankAccountId == original.BankAccountId && row.Status == "Completed" && row.PeriodEnd >= date,
                cancellationToken) || await context.BankStatementLines.AnyAsync(
                row => row.MatchedBankTransactionId == original.Id, cancellationToken))
            {
                throw new ValidationException("Review the bank reconciliation before correcting this withdrawal.");
            }
            if (await context.BankTransactions.AnyAsync(row => row.ReversalOfTransactionId == original.Id, cancellationToken))
            {
                throw new ValidationException("A bank reversal already exists; review its link before retrying.");
            }
            var reversal = new BankTransaction
            {
                RequestId = Guid.NewGuid(),
                RequestFingerprint = "CashExpenseCorrection." + payment.Id,
                BankAccountId = original.BankAccountId,
                CompanyId = original.CompanyId,
                TransactionDate = date,
                Direction = BankTransactionDirection.MoneyIn,
                Amount = original.Amount,
                Currency = original.Currency,
                CurrencyDecimalPlaces = original.CurrencyDecimalPlaces,
                Status = "Posted",
                Reference = payment.Reference,
                Description = "Reverse incorrect bank withdrawal for cash expense EXP-" + payment.Id,
                Notes = "Accounting correction only; no actual bank transfer. Original expense retained.",
                ReversalOfTransactionId = original.Id,
                CreatedDate = now,
                PostedDate = now
            };
            context.BankTransactions.Add(reversal);
            await context.SaveChangesAsync(cancellationToken);
            link.ReversalTransactionId = reversal.Id;
        }

        private static async Task ReverseJournalAsync(
            BankingDbContext context, PaymentBankingSource payment, CashExpenseJournal journal,
            DateTime now, CancellationToken cancellationToken)
        {
            var sourceId = "CashExpense:" + payment.Id + ":void";
            var exists = await context.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS Value FROM accounting.JournalEntries
                WHERE CompanyId={payment.CompanyId} AND Source='Reversal' AND SourceDocumentId={sourceId}
                """).SingleAsync(cancellationToken);
            if (exists != 0)
            {
                return;
            }
            if (journal.Status != "Posted")
            {
                throw new ValidationException("Review the cash expense journal before reversing it.");
            }
            var number = "EXP-CASH-VOID-" + payment.Id;
            var date = DateOnly.FromDateTime(now);
            if (date < payment.PaymentDate)
            {
                date = payment.PaymentDate;
            }
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO accounting.JournalEntries
                    (CompanyId,EntryNumber,EntryDate,Branch,Currency,ExchangeRate,Narration,Reference,
                     Source,SourceDocumentId,SourceDocumentNumber,Status,TotalDebit,TotalCredit,
                     ReversalOfJournalEntryId,CreatedDate,PostedDate)
                SELECT CompanyId,{number},{date},Branch,Currency,ExchangeRate,'Void cash expense',Reference,
                    'Reversal',{sourceId},SourceDocumentNumber,'Posted',TotalCredit,TotalDebit,Id,{now},{now}
                FROM accounting.JournalEntries WHERE Id={journal.Id};
                DECLARE @entry int=CONVERT(int,SCOPE_IDENTITY());
                INSERT INTO accounting.JournalEntryLines
                    (JournalEntryId,CompanyId,LineNumber,AccountId,Description,DebitAmount,CreditAmount,BaseDebitAmount,BaseCreditAmount)
                SELECT @entry,CompanyId,LineNumber,AccountId,'Void cash expense',CreditAmount,DebitAmount,BaseCreditAmount,BaseDebitAmount
                FROM accounting.JournalEntryLines WHERE JournalEntryId={journal.Id};
                UPDATE accounting.JournalEntries SET Status='Reversed',ReversedDate={now},ModifiedDate={now} WHERE Id={journal.Id};
                """, cancellationToken);
            await FinanceAudit.WriteAsync(context, "CashExpenseJournal", payment.Id.ToString(), "Reversed", null,
                new Dictionary<string, object?> { ["CompanyId"] = payment.CompanyId, ["JournalEntryId"] = journal.Id, ["SourceDocumentId"] = sourceId }, cancellationToken);
        }

        private sealed class CashExpenseDetail
        {
            public string Category { get; set; } = "";
            public decimal Rate { get; set; }
            public string RateBaseCurrency { get; set; } = "";
            public string RateQuoteCurrency { get; set; } = "";
            public string CompanyCurrency { get; set; } = "";
        }

        private sealed class CashExpenseJournal
        {
            public int Id { get; set; }
            public string Status { get; set; } = "";
            public string Currency { get; set; } = "";
            public decimal TotalDebit { get; set; }
            public decimal TotalCredit { get; set; }
        }
    }
}

