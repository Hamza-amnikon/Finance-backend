using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpenseService.API.Repositories
{
    public class ExpenseRepository : IExpenseRepository
    {
        private readonly ExpenseDbContext _context;

        public ExpenseRepository(
            ExpenseDbContext context)
        {
            _context = context;
        }

        public IQueryable<Expense> Query(
            ExpenseQueryDto query)
        {
            var rows = _context.Expenses.AsNoTracking();
            if (query.AllowedCompanyIds != null)
            {
                rows = rows.Where(row => query.AllowedCompanyIds.Contains(row.CompanyId));
            }

            if (query.AllowedCompanyIds is { } companies)
            {
                rows = companies.Length == 0 ? rows.Where(_ => false) : rows.Where(row => companies.Contains(row.CompanyId));
            }

            if (query.CompanyId.HasValue)
            {
                rows = rows.Where(row =>
                    row.CompanyId == query.CompanyId);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var text = query.Search.Trim();

                rows = rows.Where(row =>
                    row.Supplier.Contains(text) ||
                    row.Category.Contains(text) ||
                    row.Reference.Contains(text));
            }

            if (!string.IsNullOrEmpty(query.Status))
            {
                rows = rows.Where(row =>
                    row.Status == query.Status);
            }

            if (query.From.HasValue)
            {
                rows = rows.Where(row =>
                    row.Date >= query.From);
            }

            if (query.To.HasValue)
            {
                rows = rows.Where(row =>
                    row.Date <= query.To);
            }

            return rows;
        }

        public Task<Expense?> GetByIdAsync(
            int id,
            CancellationToken cancellationToken)
        {
            return _context.Expenses
                .Include(row => row.Company)
                .Include(row => row.BankAccount)
                .Include(row => row.Receipt)
                .SingleOrDefaultAsync(
                    row => row.Id == id,
                    cancellationToken);
        }

        public Task<Expense?> GetByRequestIdAsync(
            Guid requestId,
            CancellationToken cancellationToken)
        {
            return _context.Expenses
                .Include(row => row.Company)
                .Include(row => row.BankAccount)
                .SingleOrDefaultAsync(
                    row => row.RequestId == requestId,
                    cancellationToken);
        }

        public Task<Company?> GetCompanyAsync(
            int id,
            CancellationToken cancellationToken)
        {
            return _context.Companies
                .FindAsync([id], cancellationToken)
                .AsTask();
        }

        public Task<BankAccount?> GetAccountAsync(
            int id,
            CancellationToken cancellationToken)
        {
            return _context.BankAccounts
                .FindAsync([id], cancellationToken)
                .AsTask();
        }

        public async Task SaveAsync(
            Expense expense,
            byte[]? rowVersion,
            CancellationToken cancellationToken)
        {
            if (expense.Id == 0)
            {
                _context.Expenses.Add(expense);
            }
            else
            {
                _context.Entry(expense)
                    .Property(row => row.RowVersion)
                    .OriginalValue = rowVersion!;
            }

            var fundingChanged = expense.IsPettyCashFunding ||
                (_context.Entry(expense).State != EntityState.Added && _context.Entry(expense).OriginalValues.GetValue<bool>(nameof(Expense.IsPettyCashFunding)));
            if (fundingChanged)
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
                await ExpenseService.API.Services.PettyCashService.LockAsync(_context, expense.CompanyId, expense.Currency, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                await ExpenseService.API.Services.PettyCashService.ValidateBalanceAsync(_context, expense.CompanyId, expense.Currency, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            else
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
        }
    }
}
