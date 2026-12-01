using SalesInvoiceService.API.Models;

namespace SalesInvoiceService.API.Repositories
{
    public interface IPaymentTermRepository
    {
        Task<List<PaymentTerm>> GetActiveAsync(
            CancellationToken cancellationToken);
    }
}
