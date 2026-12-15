using SparkFinance.Database;
using System.Data;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Models;

namespace SalesInvoiceService.API.Repositories
{
    public class SalesInvoiceRepository : ISalesInvoiceRepository
    {
        private readonly SalesInvoiceDbContext _context;

        public SalesInvoiceRepository(
            SalesInvoiceDbContext context)
        {
            _context = context;
        }

        public async Task<SalesInvoice> CreateAsync(
            SalesInvoice invoice,
            CancellationToken cancellationToken)
        {
            _context.SalesInvoices.Add(invoice);

            await _context.SaveChangesAsync(cancellationToken);

            return invoice;
        }

        public async Task<SalesInvoice> IssueAsync(
            SalesInvoice invoice,
            byte[] rowVersion,
            CancellationToken cancellationToken)
        {
            await using var transaction = await _context.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            var saved = await _context.SalesInvoices
                .LockForUpdate(_context, "Id", invoice.Id)
                .AsNoTracking()
                .SingleAsync(cancellationToken);

            if (!saved.RowVersion.SequenceEqual(rowVersion))
            {
                throw new DbUpdateConcurrencyException();
            }

            if (!string.IsNullOrEmpty(saved.InvoiceNumber))
            {
                var existing = await GetByIdAsync(saved.Id, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return existing!;
            }

            if (saved.Status != SalesInvoiceStatus.Draft)
            {
                throw new InvalidOperationException("Only draft invoices can be issued.");
            }

            invoice.InvoiceNumber = await DocumentNumbering.NextAsync(
                _context, "INV", invoice.Branch, invoice.InvoiceDate, cancellationToken);

            _context.SalesInvoices.Attach(invoice);
            _context.Entry(invoice).State = EntityState.Modified;
            _context.Entry(invoice).Property(entry => entry.RowVersion)
                .OriginalValue = rowVersion;

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return invoice;
        }

        public async Task<SalesInvoice?> GetByIdAsync(
            int id,
            CancellationToken cancellationToken)
        {
            return await _context.SalesInvoices
                .AsNoTracking()
                .Include(invoice => invoice.Items)
                .FirstOrDefaultAsync(
                    invoice => invoice.Id == id,
                    cancellationToken);
        }

        public async Task<(List<SalesInvoice> Data, int Total)>
            GetAllAsync(
                int page,
                int pageSize,
                CancellationToken cancellationToken,
                string? branch = null,
                string[]? allowedBranches = null)
        {
            var query = _context.SalesInvoices.AsNoTracking();

            if (allowedBranches != null)
            {
                query = query.Where(invoice => allowedBranches.Contains(invoice.Branch));
            }

            if (!string.IsNullOrWhiteSpace(branch))
            {
                var billingBranch = branch.Trim();
                query = query.Where(invoice => invoice.Branch == billingBranch);
            }

            var total = await query.CountAsync(cancellationToken);

            var offset = ((long)page - 1) * pageSize;

            if (offset >= total)
            {
                return ([], total);
            }

            var invoices = await query
                .OrderByDescending(invoice => invoice.CreatedDate)
                .ThenByDescending(invoice => invoice.Id)
                .Skip((int)offset)
                .Take(pageSize)
                .Include(invoice => invoice.Items)
                .ToListAsync(cancellationToken);

            return (invoices, total);
        }
    }
}
