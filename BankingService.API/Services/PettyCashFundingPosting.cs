using System.ComponentModel.DataAnnotations;
using BankingService.API.Data;
using BankingService.API.Models;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Auditing;

namespace BankingService.API.Services
{
    internal static class PettyCashFundingPosting
    {
        // Only the original flagged expense is posted. Tracker spending is never read here.
        public static async Task PostAsync(BankingDbContext context, PaymentBankingSource payment, PaymentBankingLink link, DateTime now, CancellationToken token)
        {
            var enabled = await context.Database.SqlQuery<int>($"SELECT CASE WHEN COL_LENGTH('expenses.Expenses','IsPettyCashFunding') IS NULL THEN 0 ELSE 1 END AS Value").SingleAsync(token);
            if (enabled == 0)
            {
                return;
            }
            var funding = await context.Database.SqlQuery<bool>($"SELECT IsPettyCashFunding AS Value FROM expenses.Expenses WHERE Id={payment.Id}").SingleAsync(token);
            if (!funding)
            {
                return;
            }
            var sourceId = payment.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var existing = await context.Database.SqlQuery<FundingJournal>($"""
                SELECT Id,Status,Currency,TotalDebit,TotalCredit FROM accounting.JournalEntries
                WHERE CompanyId={payment.CompanyId} AND Source='Expense' AND SourceDocumentId={sourceId}
                """).SingleOrDefaultAsync(token);
            if (payment.Status == "Voided")
            {
                if (existing == null || !link.ReversalTransactionId.HasValue ||
                    !await context.BankTransactions.AnyAsync(row => row.Id == link.ReversalTransactionId && row.Status == "Posted", token))
                {
                    return;
                }
                var reversalSource = "PettyCashFunding:" + payment.Id + ":void";
                var reversed = await context.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS Value FROM accounting.JournalEntries
                    WHERE CompanyId={payment.CompanyId} AND Source='Reversal' AND SourceDocumentId={reversalSource}
                    """).SingleAsync(token);
                if (reversed == 0)
                {
                    if (existing.Status != "Posted")
                    {
                        throw new ValidationException("Review the funding journal before reversing it.");
                    }
                    var number = "PCF-VOID-" + payment.Id;
                    var date = DateOnly.FromDateTime(now);
                    if (date < payment.PaymentDate)
                    {
                        date = payment.PaymentDate;
                    }
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT accounting.JournalEntries(CompanyId,EntryNumber,EntryDate,Branch,Currency,ExchangeRate,Narration,Reference,Source,SourceDocumentId,SourceDocumentNumber,Status,TotalDebit,TotalCredit,ReversalOfJournalEntryId,CreatedDate,PostedDate)
                        SELECT CompanyId,{number},{date},Branch,Currency,ExchangeRate,'Void petty cash funding expense',Reference,'Reversal',{reversalSource},SourceDocumentNumber,'Posted',TotalCredit,TotalDebit,Id,{now},{now}
                        FROM accounting.JournalEntries WHERE Id={existing.Id} AND Status='Posted';
                        DECLARE @entry int=CONVERT(int,SCOPE_IDENTITY());
                        INSERT accounting.JournalEntryLines(JournalEntryId,CompanyId,LineNumber,AccountId,Description,DebitAmount,CreditAmount,BaseDebitAmount,BaseCreditAmount)
                        SELECT @entry,CompanyId,LineNumber,AccountId,'Void petty cash funding expense',CreditAmount,DebitAmount,BaseCreditAmount,BaseDebitAmount
                        FROM accounting.JournalEntryLines WHERE JournalEntryId={existing.Id};
                        UPDATE accounting.JournalEntries SET Status='Reversed',ReversedDate={now},ModifiedDate={now} WHERE Id={existing.Id};
                        """, token);
                    await FinanceAudit.WriteAsync(context, "PettyCashFundingJournal", sourceId, "Reversed", null,
                        new Dictionary<string, object?> { ["CompanyId"] = payment.CompanyId, ["JournalEntryId"] = existing.Id }, token);
                }
                link.AccountingState = "Reversed";
                link.AccountingJournalEntryId = existing.Id;
                return;
            }
            if (payment.Status != "Recorded" || link.State != "Posted" || !link.BankTransactionId.HasValue)
            {
                return;
            }
            var movement = await context.BankTransactions.AsNoTracking().Include(row => row.BankAccount)
                .SingleAsync(row => row.Id == link.BankTransactionId, token);
            if (movement.Status != "Posted" || movement.CompanyId != payment.CompanyId || movement.Direction != BankTransactionDirection.MoneyOut ||
                movement.Amount != payment.Amount || movement.Currency != payment.Currency || !movement.BankAccount.AccountingAccountId.HasValue)
            {
                throw new ValidationException("The paying bank entry must match the original petty cash funding expense.");
            }
            var bankAccount = await context.AccountingAccounts.SingleAsync(row => row.Id == movement.BankAccount.AccountingAccountId, token);
            if (bankAccount.CompanyId != payment.CompanyId || bankAccount.Type != "Asset" || !bankAccount.IsActive || !bankAccount.IsPostingAccount || bankAccount.IsControlAccount)
            {
                throw new ValidationException("The paying bank must have an active company asset posting account.");
            }
            var general = await CashExpenseAccounting.GeneralExpenseAsync(context, payment.CompanyId, now, token);
            if (!general.IsActive || !general.IsPostingAccount || general.Type != "Expense" || general.IsControlAccount)
            {
                throw new ValidationException("Configure an active General Expenses posting account.");
            }
            if (existing == null)
            {
                var detail = await context.Database.SqlQuery<FundingRate>($"""
                    SELECT e.Rate,e.RateBaseCurrency,e.RateQuoteCurrency,c.Currency AS CompanyCurrency
                    FROM expenses.Expenses e JOIN expenses.Companies c ON c.Id=e.CompanyId WHERE e.Id={payment.Id}
                    """).SingleAsync(token);
                var rate = payment.Currency == detail.CompanyCurrency ? 1m
                    : detail.RateBaseCurrency == payment.Currency && detail.RateQuoteCurrency == detail.CompanyCurrency ? detail.Rate
                    : detail.RateQuoteCurrency == payment.Currency && detail.RateBaseCurrency == detail.CompanyCurrency && detail.Rate > 0 ? 1m / detail.Rate : 0m;
                rate = decimal.Round(rate, 8, MidpointRounding.AwayFromZero);
                var baseAmount = decimal.Round(payment.Amount * rate, 4, MidpointRounding.AwayFromZero);
                if (rate <= 0 || baseAmount <= 0)
                {
                    throw new ValidationException("The funding expense needs a valid saved rate to company currency.");
                }
                var number = "EXP-FUND-" + payment.Id;
                var branches = await context.Database.SqlQuery<string>($"SELECT Name AS Value FROM amnikon.Branches WHERE AccountingCompanyId={payment.CompanyId} AND IsActive=1").ToListAsync(token);
                var branch = branches.Count == 1 ? branches[0] : "";
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT accounting.JournalEntries(CompanyId,EntryNumber,EntryDate,Branch,Currency,ExchangeRate,Narration,Reference,Source,SourceDocumentId,SourceDocumentNumber,Status,TotalDebit,TotalCredit,CreatedDate,PostedDate)
                    VALUES({payment.CompanyId},{number},{payment.PaymentDate},{branch},{payment.Currency},{rate},'Petty cash funding expense',{payment.Reference},'Expense',{sourceId},{payment.PaymentNumber},'Posted',{payment.Amount},{payment.Amount},{now},{now});
                    DECLARE @entry int=CONVERT(int,SCOPE_IDENTITY());
                    INSERT accounting.JournalEntryLines(JournalEntryId,CompanyId,LineNumber,AccountId,Description,DebitAmount,CreditAmount,BaseDebitAmount,BaseCreditAmount)
                    VALUES(@entry,{payment.CompanyId},1,{general.Id},'Petty cash funding expense',{payment.Amount},0,{baseAmount},0),
                          (@entry,{payment.CompanyId},2,{bankAccount.Id},'Petty cash funding payment',0,{payment.Amount},0,{baseAmount});
                    """, token);
                existing = await context.Database.SqlQuery<FundingJournal>($"""
                    SELECT Id,Status,Currency,TotalDebit,TotalCredit FROM accounting.JournalEntries
                    WHERE CompanyId={payment.CompanyId} AND Source='Expense' AND SourceDocumentId={sourceId}
                    """).SingleAsync(token);
                await FinanceAudit.WriteAsync(context, "PettyCashFundingJournal", sourceId, "Created", null,
                    new Dictionary<string, object?> { ["CompanyId"] = payment.CompanyId, ["JournalEntryId"] = existing.Id, ["Amount"] = payment.Amount,
                        ["Currency"] = payment.Currency, ["DebitAccountId"] = general.Id, ["CreditAccountId"] = bankAccount.Id }, token);
            }
            var bankCredit = await context.Database.SqlQuery<decimal>($"SELECT COALESCE(SUM(CreditAmount-DebitAmount),0) AS Value FROM accounting.JournalEntryLines WHERE JournalEntryId={existing.Id} AND AccountId={bankAccount.Id} AND CompanyId={payment.CompanyId}").SingleAsync(token);
            if (existing.Status != "Posted" || existing.Currency != payment.Currency || existing.TotalDebit != payment.Amount || existing.TotalCredit != payment.Amount || bankCredit != payment.Amount)
            {
                throw new ValidationException("The existing funding journal needs review; a duplicate will not be created.");
            }
            link.AccountingJournalEntryId = existing.Id;
            link.AccountingState = "Posted";
            link.AccountingMessage = "";
        }

        private sealed class FundingJournal
        {
            public int Id { get; set; }
            public string Status { get; set; } = "";
            public string Currency { get; set; } = "";
            [Microsoft.EntityFrameworkCore.Precision(19,4)]
            public decimal TotalDebit { get; set; }
            [Microsoft.EntityFrameworkCore.Precision(19,4)]
            public decimal TotalCredit { get; set; }
        }
        private sealed class FundingRate
        {
            [Microsoft.EntityFrameworkCore.Precision(18,6)]
            public decimal Rate { get; set; }
            public string RateBaseCurrency { get; set; } = "";
            public string RateQuoteCurrency { get; set; } = "";
            public string CompanyCurrency { get; set; } = "";
        }
    }
}
