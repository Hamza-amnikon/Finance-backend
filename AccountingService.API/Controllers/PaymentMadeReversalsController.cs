using System.ComponentModel.DataAnnotations;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using SparkFinance.Http;

namespace AccountingService.API.Controllers
{
    [ApiController]
    [Route("api/accounting-postings/payments-made")]
    [FinanceInternalService("payments-made.reverse")]
    [ServiceFilter(typeof(InternalPostingCompanyFilter))]
    public class PaymentMadeReversalsController : ControllerBase
    {
        private readonly PaymentMadeReversalService _service;

        public PaymentMadeReversalsController(PaymentMadeReversalService service)
        {
            _service = service;
        }

        [HttpPost("{paymentId:int:min(1)}/reverse")]
        public async Task<IActionResult> Reverse(
            int paymentId,
            CancellationToken cancellationToken)
        {
            try
            {
                return Ok(await _service.ReverseAsync(paymentId, cancellationToken));
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
            catch (ValidationException exception)
            {
                return Conflict(new { message = exception.Message });
            }
        }
    }
}
