using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.DTOs;

namespace SalesInvoiceService.API.Services
{
    public static class InvoiceReceivingBankResolver
    {
        public static async Task<InvoiceReceivingBankAccountDto> ResolveAsync(
            SalesInvoiceDbContext context,
            string branchName,
            CancellationToken cancellationToken)
        {
            var branch = await context.BranchMasters
                .AsNoTracking()
                .Where(row => row.Name == branchName && row.IsActive)
                .Select(row => new
                {
                    row.AccountingCompanyId,
                    row.BankAccountName,
                    row.BankAccountNumber,
                    row.BankIban,
                    row.BankName
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (branch?.AccountingCompanyId == null)
            {
                throw new InvalidOperationException(
                    "Link the billing branch to its accounting company before recording a payment.");
            }

            var accounts = await context.Database
                .SqlQuery<InvoiceReceivingBankAccountDto>($"""
                    SELECT Id, Name, BankName, AccountNumber, LastFour, Currency, CurrencyDecimalPlaces, AccountingAccountId
                    FROM [expenses].[BankAccounts]
                    WHERE CompanyId = {branch.AccountingCompanyId.Value}
                        AND IsActive = 1
                    """)
                .ToListAsync(cancellationToken);

            var configuredNumber = string.IsNullOrWhiteSpace(branch.BankAccountNumber)
                ? branch.BankIban
                : branch.BankAccountNumber;
            var accountNumber = NormalizeAccountNumber(configuredNumber);
            if (accountNumber.Length == 0)
            {
                throw new InvalidOperationException(
                    "Enter the bank account number or IBAN in Billing Branch Settings before recording a payment.");
            }

            accounts = accounts.Where(account =>
                NormalizeAccountNumber(account.AccountNumber) == accountNumber).ToList();

            if (accounts.Count != 1 || !accounts[0].AccountingAccountId.HasValue)
            {
                throw new InvalidOperationException(
                    "The bank configured in Billing Branch Settings needs a matching active bank account and accounting ledger. " +
                    "Link the same account number before recording a payment.");
            }

            var linkedAccount = accounts[0];
            return new InvoiceReceivingBankAccountDto
            {
                Id = linkedAccount.Id,
                AccountingAccountId = linkedAccount.AccountingAccountId,
                Name = branch.BankAccountName.Trim(),
                BankName = branch.BankName.Trim(),
                AccountNumber = configuredNumber.Trim(),
                LastFour = accountNumber.Length > 4 ? accountNumber[^4..] : accountNumber,
                Currency = linkedAccount.Currency,
                CurrencyDecimalPlaces = linkedAccount.CurrencyDecimalPlaces
            };
        }

        private static string NormalizeAccountNumber(string? value)
        {
            return string.Concat((value ?? "").Where(character =>
                !char.IsWhiteSpace(character) && character != '-')).ToUpperInvariant();
        }
    }
}
