using SalesInvoiceService.API.Models;

namespace SalesInvoiceService.API.Services
{
    public interface IPaymentTermService
    {
        Task<List<PaymentTerm>> GetActiveAsync(
            CancellationToken cancellationToken);
    }
}
