using Microsoft.AspNetCore.Mvc;
using SalesInvoiceService.API.Services;
using SparkFinance.Http;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/payment-terms")]
    public class PaymentTermsController : ControllerBase
    {
        private readonly IPaymentTermService _service;

        public PaymentTermsController(
            IPaymentTermService service)
        {
            _service = service;
        }

        [HttpGet]
        public async Task<IActionResult> GetActive(
            CancellationToken cancellationToken)
        {
            try
            {
                var paymentTerms = await _service.GetActiveAsync(
                    cancellationToken);

                return Ok(paymentTerms);
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }
    }
}
