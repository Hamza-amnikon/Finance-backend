using SparkFinance.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Services;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/sales-invoices")]
    public class SalesInvoicesController : ControllerBase
    {
        private readonly ICurrencyService _currencyService;
        private readonly InvoiceTaxSettingsService _taxSettings;
        private readonly ISalesInvoiceCalculator _calculator;
        private readonly ISalesInvoiceService _invoiceService;

        public SalesInvoicesController(
            ICurrencyService currencyService,
            ISalesInvoiceCalculator calculator,
            ISalesInvoiceService invoiceService,
            InvoiceTaxSettingsService taxSettings)
        {
            _currencyService = currencyService;
            _taxSettings = taxSettings;
            _calculator = calculator;
            _invoiceService = invoiceService;
        }

        [HttpGet]
        public async Task<IActionResult> GetAll(
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            [FromQuery] string? branch = null)
        {
            if (page < 1 || pageSize < 1 || pageSize > 100)
            {
                return BadRequest(new
                {
                    message =
                        "Page must be at least 1. " +
                        "Page size must be between 1 and 100."
                });
            }

            try
            {
                var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
                Response.Headers.CacheControl = "no-store";

                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                if (!string.IsNullOrWhiteSpace(branch) && !scope.Allows(branch.Trim()))
                {
                    return StatusCode(403);
                }

                var result = await _invoiceService.GetAllAsync(
                    page,
                    pageSize,
                    cancellationToken,
                    branch,
                    scope.Branches);

                return Ok(new
                {
                    data = result.Data,
                    total = result.Total,
                    page,
                    pageSize
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpPost("preview")]
        public async Task<IActionResult> Preview(
            [FromServices] FinanceCompanyAccess access,
            [FromBody] CreateSalesInvoiceDto dto,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
            if (!scope.Allows(dto.Branch.Trim()))
            {
                return StatusCode(scope.Status == 200 ? 403 : scope.Status);
            }

            var currency = await _currencyService.GetByCodeAsync(
                dto.Currency,
                cancellationToken);

            if (currency == null)
            {
                return BadRequest(new
                {
                    message = "Select an active currency."
                });
            }

            if (dto.Items == null ||
                dto.Items.Count == 0 ||
                dto.Items.Any(item => item == null))
            {
                return BadRequest(new
                {
                    message = "Add at least one valid service line."
                });
            }

            var invoice = new SalesInvoice
            {
                ClientId = dto.ClientId,
                InvoiceDate = dto.InvoiceDate,
                DueDate = dto.DueDate,
                Currency = currency.CurrencyCode,
                Branch = dto.Branch.Trim(),
                Status = SalesInvoiceStatus.Draft,
                Items = dto.Items.Select(item =>
                    new SalesInvoiceItem
                    {
                        ServiceName = item.ServiceName.Trim(),
                        Description = item.Description?.Trim()
                            ?? string.Empty,
                        Unit = item.Unit,
                        Quantity = item.Quantity,
                        UnitPrice = item.UnitPrice,
                        DiscountEnabled = item.DiscountEnabled,
                        DiscountType = item.DiscountType,
                        DiscountValue = item.DiscountValue,
                        DiscountAmount = item.DiscountEnabled
                            ? item.DiscountAmount
                            : 0m
                    }).ToList()
            };

            try
            {
                await _taxSettings.ApplyAsync(invoice, dto.Items, cancellationToken);
                _calculator.Calculate(
                    invoice,
                    currency.DecimalPlaces);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (OverflowException)
            {
                return BadRequest(new
                {
                    message = "Invoice amounts exceed the supported range."
                });
            }

            return Ok(new
            {
                currency = invoice.Currency,
                subTotal = invoice.SubTotal,
                discountTotal = invoice.DiscountTotal,
                taxTotal = invoice.TaxTotal,
                grandTotal = invoice.GrandTotal,
                items = invoice.Items.Select(item => new
                {
                    lineNumber = item.LineNumber,
                    serviceName = item.ServiceName,
                    unit = item.Unit,
                    quantity = item.Quantity,
                    unitPrice = item.UnitPrice,
                    discountEnabled = item.DiscountEnabled,
                    discountAmount = item.DiscountAmount,
                    taxRate = item.TaxRate,
                    lineSubTotal = item.LineSubTotal,
                    taxAmount = item.TaxAmount,
                    lineTotal = item.LineTotal
                })
            });
        }

        [HttpPost]
        public async Task<IActionResult> Create(
            [FromServices] FinanceCompanyAccess access,
            [FromBody] CreateSalesInvoiceDto dto,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
                if (!scope.AllowsAction(dto.Branch.Trim(), scope.CreatableBranches))
                {
                    return StatusCode(scope.Status == 200 ? 403 : scope.Status);
                }

                var invoice = await _invoiceService.CreateAsync(
                    dto,
                    cancellationToken);

                return CreatedAtAction(
                    nameof(GetById),
                    new
                    {
                        id = invoice.Id
                    },
                    invoice);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (OverflowException)
            {
                return BadRequest(new
                {
                    message = "Invoice amounts exceed the supported range."
                });
            }
            catch (HttpRequestException)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new
                    {
                        message =
                            "ClientService is unavailable or returned an error. " +
                            "Try again later."
                    });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                return StatusCode(
                    StatusCodes.Status504GatewayTimeout,
                    new
                    {
                        message =
                            "ClientService took too long to respond. " +
                            "Try again later."
                    });
            }
        }

        [HttpPost("{id:int}/issue")]
        public async Task<IActionResult> Issue(
            int id,
            [FromServices] FinanceCompanyAccess access,
            [FromBody] IssueSalesInvoiceDto dto,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var existing = await _invoiceService.GetByIdAsync(id, cancellationToken);
                if (existing == null || !scope.Allows(existing.Branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(existing.Branch, scope.IssuableBranches))
                {
                    return StatusCode(403);
                }

                var invoice = await _invoiceService.IssueAsync(id, dto, cancellationToken);
                return invoice == null
                    ? NotFound(new
                    {
                        message = "Invoice not found."
                    })
                    : Ok(invoice);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new
                {
                    message = "Invoice changed since you opened it. Reload it before issuing."
                });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new
                {
                    message = exception.Message
                });
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (OverflowException)
            {
                return BadRequest(new
                {
                    message = "Invoice amounts exceed the supported range."
                });
            }
            catch (HttpRequestException)
            {
                return StatusCode(503, new
                {
                    message =
                        "A required finance service is unavailable. " +
                        "The invoice may already be issued; try issuing it again to complete the accounting posting."
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return StatusCode(504, new
                {
                    message =
                        "A required finance service took too long to respond. " +
                        "Try issuing the invoice again."
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpPost("{id:int}/email")]
        public async Task<IActionResult> Email(
            int id,
            [FromServices] SalesInvoiceService.API.Data.SalesInvoiceDbContext emailContext,
            [FromServices] FinanceCompanyAccess access,
            [FromServices] InvoiceEmailService emailService,
            [FromServices] IClientApiService clientApiService,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var invoice = await _invoiceService.GetByIdAsync(id, cancellationToken);
            if (invoice == null || !scope.Allows(invoice.Branch))
            {
                return NotFound();
            }

            if (!scope.AllowsAction(invoice.Branch, scope.ExportableBranches))
            {
                return StatusCode(403);
            }

            if (invoice.Status != SalesInvoiceStatus.Issued)
            {
                return Conflict(new
                {
                    message = "Only issued invoices can be emailed."
                });
            }

            try
            {
                var client = await clientApiService.GetByIdAsync(
                    invoice.ClientId,
                    cancellationToken);
                if (string.IsNullOrWhiteSpace(client?.Email))
                {
                    return Conflict(new
                    {
                        message = "Add an email address to this client before sending the invoice."
                    });
                }

                await emailService.SendAsync(
                    invoice,
                    client.Email,
                    scope.ActorId,
                    cancellationToken);

                var emailState = await InvoiceEmailTracking.RecordAsync(
                    emailContext,
                    id,
                    DateTime.UtcNow,
                    CancellationToken.None);

                return Ok(new
                {
                    message = "Invoice email sent.",
                    emailSentAtUtc = emailState.EmailSentAtUtc,
                    rowVersion = emailState.RowVersion
                });
            }
            catch (InvalidOperationException exception)
            {
                return StatusCode(503, new
                {
                    message = exception.Message
                });
            }
            catch (FormatException)
            {
                return BadRequest(new
                {
                    message = "Enter a valid recipient email address."
                });
            }
            catch (System.Net.Mail.SmtpException)
            {
                return StatusCode(502, new
                {
                    message = "The email provider did not accept this message. Check its settings before retrying."
                });
            }
            catch (MailKit.CommandException)
            {
                return StatusCode(502, new
                {
                    message = "The email provider did not accept this message. Check delivery before retrying."
                });
            }
            catch (MailKit.ProtocolException)
            {
                return StatusCode(502, new
                {
                    message = "The email provider connection failed. Check delivery before retrying."
                });
            }
            catch (MailKit.Security.AuthenticationException)
            {
                return StatusCode(502, new
                {
                    message = "Invoice email authentication failed. Ask an administrator to check the SMTP credentials."
                });
            }
            catch (System.Net.Sockets.SocketException)
            {
                return StatusCode(502, new
                {
                    message = "The email provider could not be reached."
                });
            }
            catch (IOException)
            {
                return StatusCode(502, new
                {
                    message = "Invoice email could not be prepared or delivered."
                });
            }
        }

        [HttpPost("{id:int}/payments/{paymentId:int}/email")]
        public async Task<IActionResult> EmailPaymentInvoice(
            int id,
            int paymentId,
            [FromServices] FinanceCompanyAccess access,
            [FromServices] ISalesInvoicePaymentService paymentService,
            [FromServices] IClientApiService clientApiService,
            [FromServices] InvoiceEmailService emailService,
            [FromServices] SalesInvoiceService.API.Data.SalesInvoiceDbContext paymentContext,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var invoice = await _invoiceService.GetByIdAsync(id, cancellationToken);
            if (invoice == null || !scope.Allows(invoice.Branch))
            {
                return NotFound();
            }

            if (!scope.AllowsAction(invoice.Branch, scope.ExportableBranches))
            {
                return StatusCode(403);
            }

            if (invoice.Status != SalesInvoiceStatus.Issued)
            {
                return Conflict(new
                {
                    message = "Only issued invoices can be emailed."
                });
            }

            var summary = await paymentService.GetSummaryAsync(id, cancellationToken);
            var payment = summary?.Payments.FirstOrDefault(item => item.Id == paymentId);
            if (payment == null)
            {
                return NotFound(new
                {
                    message = "Payment not found on this invoice."
                });
            }

            if (payment.Status != "Recorded")
            {
                return Conflict(new
                {
                    message = "Only recorded payments can be emailed."
                });
            }

            var client = await clientApiService.GetByIdAsync(invoice.ClientId, cancellationToken);
            if (string.IsNullOrWhiteSpace(client?.Email))
            {
                return Conflict(new
                {
                    message = "Add an email address to this client before sending the payment invoice."
                });
            }

            var paidToDate = summary!.Payments
                .Where(item =>
                    item.Status == "Recorded" &&
                    (item.PaymentDate < payment.PaymentDate ||
                     (item.PaymentDate == payment.PaymentDate && item.Id <= payment.Id)))
                .Sum(item => item.Amount);
            var paymentTotals = new InvoicePdfPaymentSummary
            {
                PaymentAmount = payment.Amount,
                PaidAmount = paidToDate,
                BalanceDue = Math.Max(0m, summary.AdjustedInvoiceTotal - paidToDate)
            };

            try
            {
                await emailService.SendAsync(
                    invoice,
                    client.Email,
                    scope.ActorId,
                    cancellationToken,
                    paymentTotals,
                    payment.PaymentNumber,
                    paymentReceipt: payment);

                var sentAtUtc = DateTime.UtcNow;
                var saved = await paymentContext.SalesInvoicePayments
                    .Where(row =>
                        row.Id == paymentId &&
                        row.SalesInvoiceId == id &&
                        row.Status == "Recorded")
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(row => row.EmailSentAtUtc, sentAtUtc),
                        cancellationToken);

                if (saved != 1)
                {
                    return Conflict(new
                    {
                        message = "The email was accepted, but its sent status could not be saved. Check delivery before retrying."
                    });
                }

                return Ok(new
                {
                    message = "Payment receipt email sent.",
                    emailSentAtUtc = sentAtUtc
                });
            }
            catch (InvalidOperationException exception)
            {
                return StatusCode(503, new { message = exception.Message });
            }
            catch (FormatException)
            {
                return Conflict(new { message = "The client's saved email address is invalid." });
            }
            catch (MailKit.Security.AuthenticationException)
            {
                return StatusCode(502, new { message = "Invoice email authentication failed. Check the SMTP credentials." });
            }
            catch (MailKit.CommandException)
            {
                return StatusCode(502, new { message = "The email provider did not accept this message. Check delivery before retrying." });
            }
            catch (MailKit.ProtocolException)
            {
                return StatusCode(502, new { message = "The email provider connection failed. Check delivery before retrying." });
            }
            catch (System.Net.Sockets.SocketException)
            {
                return StatusCode(502, new { message = "The email provider could not be reached." });
            }
            catch (IOException)
            {
                return StatusCode(502, new { message = "The payment invoice email could not be prepared or delivered." });
            }
        }

        [HttpPost("estimates/{id:int}/email")]
        public async Task<IActionResult> EmailEstimate(
            int id,
            [FromServices] SalesInvoiceService.API.Data.SalesInvoiceDbContext quotationContext,
            [FromServices] FinanceCompanyAccess access,
            [FromServices] IEstimateApiService estimateApiService,
            [FromServices] IClientApiService clientApiService,
            [FromServices] IBranchService branchService,
            [FromServices] InvoiceEmailService emailService,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/estimates", cancellationToken);
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            try
            {
                var estimate = await estimateApiService.GetByIdAsync(
                    id,
                    cancellationToken);
                if (estimate == null || !scope.Allows(estimate.Branch))
                {
                    return NotFound();
                }

                if (!scope.AllowsAction(estimate.Branch, scope.ExportableBranches))
                {
                    return StatusCode(403);
                }

                if ((estimate.Status != 1 && estimate.Status != 2) ||
                    string.IsNullOrWhiteSpace(estimate.EstimateNumber))
                {
                    return Conflict(new
                    {
                        message = "Only numbered quotations that are Issued or Accepted can be emailed."
                    });
                }

                var client = await clientApiService.GetByIdAsync(
                    estimate.ClientId,
                    cancellationToken);
                if (string.IsNullOrWhiteSpace(client?.Email))
                {
                    return Conflict(new
                    {
                        message = "Add an email address to this client before sending the quotation."
                    });
                }

                var branch = await branchService.GetByNameAsync(
                    estimate.Branch,
                    cancellationToken);
                var profile = branch == null
                    ? null
                    : await branchService.GetInvoiceProfileAsync(
                        branch.Id,
                        cancellationToken);
                if (profile == null || string.IsNullOrWhiteSpace(profile.CompanyName))
                {
                    return Conflict(new
                    {
                        message = "Add company document details to this branch before emailing the quotation."
                    });
                }

                var document = new SalesInvoiceResponseDto
                {
                    Id = estimate.Id,
                    ClientId = estimate.ClientId,
                    InvoiceNumber = estimate.EstimateNumber,
                    ClientName = estimate.ClientName,
                    CompanyName = estimate.CompanyName,
                    ContactPerson = (estimate.ClientContactPerson ?? estimate.ContactPerson)?.Trim() ?? string.Empty,
                    ClientPhone = estimate.ClientPhone,
                    ClientEmail = estimate.ClientEmail,
                    BillingAddress = estimate.BillingAddress,
                    InvoiceDate = estimate.EstimateDate,
                    DueDate = estimate.ValidUntil,
                    ServicePeriodStart = estimate.ServicePeriodStart,
                    ServicePeriodEnd = estimate.ServicePeriodEnd,
                    Currency = estimate.Currency,
                    Branch = estimate.Branch,
                    SubTotal = estimate.SubTotal,
                    DiscountTotal = estimate.DiscountTotal,
                    TaxTotal = estimate.TaxTotal,
                    GrandTotal = estimate.GrandTotal,
                    Status = SalesInvoiceStatus.Issued,
                    Notes = estimate.Notes,
                    AdditionalTerms = estimate.AdditionalTerms,
                    Issuer = profile,
                    Items = estimate.Items
                };
                await emailService.SendAsync(
                    document,
                    client.Email,
                    scope.ActorId,
                    cancellationToken,
                    isEstimate: true);

                var emailState = await QuotationEmailTracking.RecordAsync(
                    quotationContext,
                    id,
                    DateTime.UtcNow,
                    CancellationToken.None);

                return Ok(new
                {
                    message = "Quotation email sent.",
                    emailSentAtUtc = emailState.EmailSentAtUtc,
                    rowVersion = emailState.RowVersion
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
            catch (HttpRequestException)
            {
                return StatusCode(502, new
                {
                    message = "Quotation or client details could not be loaded. Please retry."
                });
            }
            catch (InvalidOperationException exception)
            {
                return StatusCode(503, new { message = exception.Message });
            }
            catch (FormatException)
            {
                return Conflict(new { message = "The client's saved email address is invalid." });
            }
            catch (MailKit.Security.AuthenticationException)
            {
                return StatusCode(502, new { message = "Quotation email authentication failed. Check the SMTP credentials." });
            }
            catch (MailKit.CommandException)
            {
                return StatusCode(502, new { message = "The email provider did not accept the quotation. Check delivery before retrying." });
            }
            catch (MailKit.ProtocolException)
            {
                return StatusCode(502, new { message = "The email provider connection failed. Check delivery before retrying." });
            }
            catch (System.Net.Sockets.SocketException)
            {
                return StatusCode(502, new { message = "The email provider could not be reached." });
            }
            catch (IOException)
            {
                return StatusCode(502, new { message = "The quotation PDF could not be prepared or delivered." });
            }
        }

        [HttpGet("{id:int}/email-pdf")]
        public async Task<IActionResult> PreviewEmailPdf(
            int id,
            [FromServices] FinanceCompanyAccess access,
            [FromServices] IWebHostEnvironment environment,
            CancellationToken cancellationToken)
        {
            var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
            Response.Headers.CacheControl = "no-store";
            if (scope.Status != 200)
            {
                return StatusCode(scope.Status);
            }

            var invoice = await _invoiceService.GetByIdAsync(id, cancellationToken);
            if (invoice == null || !scope.Allows(invoice.Branch))
            {
                return NotFound();
            }

            if (!scope.AllowsAction(invoice.Branch, scope.ExportableBranches))
            {
                return StatusCode(403);
            }

            if (invoice.Status != SalesInvoiceStatus.Issued)
            {
                return Conflict(new
                {
                    message = "Only issued invoices have an email PDF preview."
                });
            }

            var pdf = new InvoicePdfRenderer(environment).Render(invoice);
            return File(
                pdf,
                "application/pdf",
                SparkFinance.Documents.PdfAttachmentName.Create("Invoice", invoice.InvoiceNumber!));
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetById(
            int id,
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/sales/invoices", cancellationToken);
                Response.Headers.CacheControl = "no-store";

                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var invoice = await _invoiceService.GetByIdAsync(
                    id,
                    cancellationToken);

                if (invoice == null || !scope.Allows(invoice.Branch))
                {
                    return NotFound(new
                    {
                        message = "Invoice not found."
                    });
                }

                return Ok(invoice);
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }
    }
}
