using System.ComponentModel.DataAnnotations;
using System.Data;
using AccountingService.API.Data;
using AccountingService.API.Models;
using Microsoft.EntityFrameworkCore;

namespace AccountingService.API.Services
{
    public class IndiaGstSetupService
    {
        private readonly AccountingDbContext _context;
        private readonly IChartOfAccountsSetupService _accounts;

        public IndiaGstSetupService(
            AccountingDbContext context,
            IChartOfAccountsSetupService accounts)
        {
            _context = context;
            _accounts = accounts;
        }

        public async Task SetupAsync(
            int companyId,
            CancellationToken cancellationToken)
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);

            var company = await _context.Companies
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    row => row.Id == companyId,
                    cancellationToken);

            if (company == null ||
                !string.Equals(
                    company.Country?.Trim(),
                    "IN",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException(
                    "Select an existing India company for GST setup.");
            }

            var types = await _context.TaxTypes
                .Where(row => row.CountryCode == "IN")
                .ToListAsync(cancellationToken);

            EnsureType(
                types,
                "GST_LOCAL",
                "CGST + SGST",
                "IndiaCgstSgst",
                "[\"CGST\",\"SGST\"]");

            EnsureType(
                types,
                "GST_INTER",
                "IGST",
                "IndiaIgst",
                "[\"IGST\"]");

            var retiredTypes = types
                .Where(row => row.Code == "GST")
                .ToList();
            var retiredTypeIds = retiredTypes.Select(row => row.Id).ToArray();

            if (await _context.TaxRates.AnyAsync(
                row => retiredTypeIds.Contains(row.TaxTypeId),
                cancellationToken))
            {
                throw new ValidationException(
                    "Existing single GST rates must be reviewed before restoring CGST, SGST, and IGST.");
            }

            foreach (var retiredType in retiredTypes)
            {
                retiredType.IsActive = false;
            }

            await _context.SaveChangesAsync(cancellationToken);
            await _accounts.SetupAsync(companyId, cancellationToken);

            var retiredKeys = new[]
            {
                "INPUT_GST", "OUTPUT_GST"
            };
            var retiredAccounts = await _context.Accounts
                .Where(row => row.CompanyId == companyId &&
                    row.SystemKey != null && retiredKeys.Contains(row.SystemKey))
                .ToListAsync(cancellationToken);
            var retiredAccountIds = retiredAccounts.Select(row => row.Id).ToArray();

            if (await _context.JournalEntryLines.AnyAsync(
                row => retiredAccountIds.Contains(row.AccountId),
                cancellationToken))
            {
                throw new ValidationException(
                    "Existing single GST postings must be reviewed before restoring CGST, SGST, and IGST accounts.");
            }

            foreach (var retiredAccount in retiredAccounts)
            {
                retiredAccount.IsActive = false;
                retiredAccount.ModifiedDate = DateTime.UtcNow;
            }

            var activeKeys = new[]
            {
                "INPUT_CGST", "INPUT_SGST", "INPUT_IGST",
                "OUTPUT_CGST", "OUTPUT_SGST", "OUTPUT_IGST"
            };
            var activeAccounts = await _context.Accounts
                .Where(row => row.CompanyId == companyId &&
                    row.SystemKey != null && activeKeys.Contains(row.SystemKey))
                .ToListAsync(cancellationToken);

            foreach (var activeAccount in activeAccounts)
            {
                activeAccount.IsActive = true;
                activeAccount.ModifiedDate = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        private void EnsureType(
            List<TaxConfigurationType> types,
            string code,
            string name,
            string treatment,
            string components)
        {
            var existing = types.SingleOrDefault(row =>
                string.Equals(
                    row.Code,
                    code,
                    StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                if (existing.Treatment != treatment ||
                    existing.ComponentNamesJson != components)
                {
                    throw new ValidationException(
                        $"India's {code} tax type needs review before GST setup.");
                }

                existing.IsActive = true;
                return;
            }

            _context.TaxTypes.Add(new TaxConfigurationType
            {
                Code = code,
                Name = name,
                CountryCode = "IN",
                Treatment = treatment,
                ComponentNamesJson = components,
                IsActive = true
            });
        }
    }
}
