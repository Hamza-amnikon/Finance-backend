using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Models;

namespace SalesInvoiceService.API.Repositories
{
    public class PaymentTermRepository : IPaymentTermRepository
    {
        private readonly SalesInvoiceDbContext _context;

        public PaymentTermRepository(
            SalesInvoiceDbContext context)
        {
            _context = context;
        }

        public Task<List<PaymentTerm>> GetActiveAsync(
            CancellationToken cancellationToken)
        {
            return _context.PaymentTerms
                .AsNoTracking()
                .Where(term => term.IsActive)
                .OrderBy(term => term.Id)
                .ToListAsync(cancellationToken);
        }
    }
}
