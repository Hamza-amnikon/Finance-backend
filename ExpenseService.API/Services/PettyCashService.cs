using System.ComponentModel.DataAnnotations;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpenseService.API.Services
{
    public class PettyCashService(ExpenseDbContext context)
    {
        public static async Task LockAsync(ExpenseDbContext database, int companyId, string currency, CancellationToken token)
        {
            var key = $"Finance.PettyCash.{companyId}.{currency}";
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource={key},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
                IF @result<0 THROW 51004,'Petty cash is being updated. Please retry.',1;
                """, token);
        }

        public static async Task ValidateBalanceAsync(ExpenseDbContext database, int companyId, string currency, CancellationToken token)
        {
            var additions = await database.Expenses.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Currency == currency && row.IsPettyCashFunding && row.Status == "Recorded")
                .Select(row => new CashMovement { Date = row.Date, Amount = row.Amount }).ToListAsync(token);
            var spending = await database.PettyCashSpendings.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Currency == currency && row.Status == "Recorded")
                .Select(row => new CashMovement { Date = row.Date, Amount = -row.Amount }).ToListAsync(token);
            decimal balance = 0;
            foreach (var day in additions.Concat(spending).GroupBy(row => row.Date).OrderBy(row => row.Key))
            {
                balance += day.Sum(row => row.Amount);
                if (balance < 0)
                {
                    throw new ValidationException("This would exceed the available petty cash balance. Add funding first, or correct the spending date/amount.");
                }
            }
        }

        public async Task<PettyCashSpending> RecordAsync(PettyCashSpendingDto dto, string actor, CancellationToken token)
        {
            dto.Notes = (dto.Notes ?? "").Trim();
            dto.Reference = (dto.Reference ?? "").Trim();
            Validator.ValidateObject(dto, new ValidationContext(dto), true);
            if (dto.RequestId == Guid.Empty || dto.Date == default || dto.Date > DateOnly.FromDateTime(DateTime.Today))
            {
                throw new ValidationException("Enter a request ID and a spending date no later than today.");
            }
            if (!await context.Companies.AnyAsync(row => row.Id == dto.CompanyId, token))
            {
                throw new ValidationException("Select an existing company.");
            }
            var precision = await context.Currencies.Where(row => row.CurrencyCode == dto.Currency && row.IsActive)
                .Select(row => (int?)row.DecimalPlaces).SingleOrDefaultAsync(token)
                ?? throw new ValidationException("Select an active currency.");
            if (precision is < 0 or > 4 || decimal.Round(dto.Amount, precision) != dto.Amount)
            {
                throw new ValidationException("Use the decimal precision configured for this currency.");
            }
            await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            await LockAsync(context, dto.CompanyId, dto.Currency, token);
            var existing = await context.PettyCashSpendings.SingleOrDefaultAsync(row => row.RequestId == dto.RequestId, token);
            if (existing != null)
            {
                if (existing.CompanyId != dto.CompanyId || existing.Currency != dto.Currency || existing.Amount != dto.Amount ||
                    existing.Date != dto.Date || existing.PaidTo != dto.PaidTo.Trim() || existing.Category != dto.Category.Trim() ||
                    existing.Purpose != dto.Purpose.Trim() || existing.Notes != dto.Notes.Trim() || existing.Reference != dto.Reference.Trim() || existing.Status != "Recorded")
                {
                    throw new ValidationException("This request was already used for different spending details.");
                }
                await transaction.CommitAsync(token);
                return existing;
            }
            var row = new PettyCashSpending
            {
                RequestId = dto.RequestId,
                CompanyId = dto.CompanyId,
                Currency = dto.Currency,
                Date = dto.Date,
                Amount = dto.Amount,
                PaidTo = dto.PaidTo.Trim(),
                Category = dto.Category.Trim(),
                Purpose = dto.Purpose.Trim(),
                Notes = dto.Notes,
                Reference = dto.Reference,
                CreatedBy = actor
            };
            context.PettyCashSpendings.Add(row);
            await context.SaveChangesAsync(token);
            await ValidateBalanceAsync(context, dto.CompanyId, dto.Currency, token);
            await transaction.CommitAsync(token);
            return row;
        }

        public async Task<PettyCashSpending> VoidAsync(int id, PettyCashVoidDto dto, CancellationToken token)
        {
            Validator.ValidateObject(dto, new ValidationContext(dto), true);
            await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            var scope = await context.PettyCashSpendings.AsNoTracking().Where(row => row.Id == id)
                .Select(row => new { row.CompanyId, row.Currency }).SingleOrDefaultAsync(token)
                ?? throw new KeyNotFoundException("Spending record not found.");
            await LockAsync(context, scope.CompanyId, scope.Currency, token);
            var row = await context.PettyCashSpendings.SingleAsync(row => row.Id == id, token);
            if (row.Status == "Voided" && row.VoidReason == dto.Reason.Trim())
            {
                await transaction.CommitAsync(token);
                return row;
            }
            if (row.Status != "Recorded")
            {
                throw new ValidationException("This spending record is already voided.");
            }
            ExpenseHelper.CheckVersion(row.RowVersion, dto.RowVersion);
            row.Status = "Voided";
            row.VoidReason = dto.Reason.Trim();
            row.VoidedAtUtc = DateTime.UtcNow;
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return row;
        }

        public async Task<object> GetAsync(int companyId, string currency, DateOnly month, CancellationToken token)
        {
            month = new DateOnly(month.Year, month.Month, 1);
            var end = month.AddMonths(1);
            var added = await context.Expenses.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Currency == currency && row.IsPettyCashFunding && row.Status == "Recorded" && row.Date < end)
                .Select(row => new { row.Id, row.Date, row.Amount, row.Reference, row.Supplier, row.Notes }).ToListAsync(token);
            var spent = await context.PettyCashSpendings.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Currency == currency && row.Status == "Recorded" && row.Date < end)
                .Select(row => new { row.Date, row.Amount }).ToListAsync(token);
            var entries = await context.PettyCashSpendings.AsNoTracking()
                .Where(row => row.CompanyId == companyId && row.Currency == currency && row.Date >= month && row.Date < end)
                .OrderByDescending(row => row.Date).ThenByDescending(row => row.Id)
                .Select(row => new { row.Id, row.Date, row.Amount, row.PaidTo, row.Category, row.Purpose, row.Notes, row.Reference, row.Status, row.VoidReason, row.ReceiptName, row.RowVersion })
                .ToListAsync(token);
            var opening = added.Where(row => row.Date < month).Sum(row => row.Amount) - spent.Where(row => row.Date < month).Sum(row => row.Amount);
            var monthAdded = added.Where(row => row.Date >= month).Sum(row => row.Amount);
            var monthSpent = spent.Where(row => row.Date >= month).Sum(row => row.Amount);
            return new
            {
                CompanyId = companyId,
                Currency = currency,
                Month = month,
                Opening = opening,
                Added = monthAdded,
                Spent = monthSpent,
                Remaining = opening + monthAdded - monthSpent,
                TotalAdded = added.Sum(row => row.Amount),
                TotalSpent = spent.Sum(row => row.Amount),
                Funding = added.Where(row => row.Date >= month).OrderByDescending(row => row.Date).ToList(),
                Entries = entries
            };
        }

        private sealed class CashMovement
        {
            public DateOnly Date { get; set; }
            public decimal Amount { get; set; }
        }
    }
}
