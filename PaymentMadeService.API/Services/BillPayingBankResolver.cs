using Microsoft.EntityFrameworkCore;
using PaymentMadeService.API.Data;
using PaymentMadeService.API.DTOs;

namespace PaymentMadeService.API.Services
{
    public static class BillPayingBankResolver
    {
        public static async Task<BillPayingBankAccountDto> ResolveAsync(
            PaymentMadeDbContext context,
            string branchName,
            CancellationToken cancellationToken)
        {
            var branch = await context.Database.SqlQuery<BranchBankSettings>($"""
                SELECT AccountingCompanyId, BankAccountName, BankAccountNumber, BankIban, BankName
                FROM [amnikon].[Branches] WHERE Name = {branchName} AND IsActive = 1
                """)
                .SingleOrDefaultAsync(cancellationToken);

            if (branch?.AccountingCompanyId == null)
            {
                throw new InvalidOperationException(
                    "Link the billing branch to its accounting company before recording a payment.");
            }

            var accounts = await context.Database.SqlQuery<BillPayingBankAccountDto>($"""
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
            return new BillPayingBankAccountDto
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

        public class BranchBankSettings
        {
            public int? AccountingCompanyId { get; set; }

            public string BankAccountNumber { get; set; } = "";

            public string BankAccountName { get; set; } = "";

            public string BankIban { get; set; } = "";

            public string BankName { get; set; } = "";
        }
    }
}
