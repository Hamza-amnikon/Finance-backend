using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Repositories;

namespace SalesInvoiceService.API.Services
{
    public class PaymentTermService : IPaymentTermService
    {
        private readonly IPaymentTermRepository _repository;

        public PaymentTermService(
            IPaymentTermRepository repository)
        {
            _repository = repository;
        }

        public Task<List<PaymentTerm>> GetActiveAsync(
            CancellationToken cancellationToken)
        {
            return _repository.GetActiveAsync(cancellationToken);
        }
    }
}
