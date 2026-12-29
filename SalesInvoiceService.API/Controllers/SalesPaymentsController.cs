using SparkFinance.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using SalesInvoiceService.API.Services;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/sales-invoices/payments")]
    public class SalesPaymentsController : ControllerBase
    {
        private readonly ISalesInvoicePaymentService _paymentService;
        private readonly ILogger<SalesPaymentsController> _logger;

        public SalesPaymentsController(
            ISalesInvoicePaymentService paymentService,
            ILogger<SalesPaymentsController> logger)
        {
            _paymentService = paymentService;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> GetPaged(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            [FromQuery] string? search = null,
            [FromQuery] DateOnly? fromDate = null,
            [FromQuery] DateOnly? toDate = null,
            [FromQuery] Guid? clientId = null,
            [FromQuery] string? branch = null,
            [FromQuery] string? currency = null,
            [FromQuery] string? paymentMode = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var scope = await FinanceCompanyAccess.GetReadScopeAsync(HttpContext, "/sales/payments", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                if (!string.IsNullOrWhiteSpace(branch) && !scope.Allows(branch.Trim()))
                {
                    return StatusCode(403);
                }

                var result = await _paymentService.GetPagedAsync(
                    page,
                    pageSize,
                    search,
                    fromDate,
                    toDate,
                    clientId,
                    branch,
                    currency,
                    paymentMode,
                    cancellationToken,
                    scope.Branches);

                return Ok(new
                {
                    data = result.Items,
                    total = result.Total,
                    page,
                    pageSize
                });
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
            catch (SqlException exception)
            {
                _logger.LogError(
                    exception,
                    "Unable to load received sales payments.");

                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        message =
                            "Payments could not be loaded. Please try again."
                    });
            }
        }
    }
}
