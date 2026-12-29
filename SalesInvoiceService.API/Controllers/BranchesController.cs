using SparkFinance.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SalesInvoiceService.API.DTOs;
using SalesInvoiceService.API.Services;

namespace SalesInvoiceService.API.Controllers
{
    [ApiController]
    [Route("api/branches")]
    public class BranchesController : ControllerBase
    {
        private readonly IBranchService _service;

        public BranchesController(IBranchService service)
        {
            _service = service;
        }

        [HttpGet("estimate-document-profile")]
        public async Task<IActionResult> GetEstimateDocumentProfile(
            [FromQuery] string branch,
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/sales/estimates", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                if (string.IsNullOrWhiteSpace(branch) || !scope.Allows(branch))
                {
                    return StatusCode(403);
                }

                var branchRecord = await _service.GetByNameAsync(branch, cancellationToken);
                if (branchRecord == null || !branchRecord.IsActive)
                {
                    return NotFound(new
                    {
                        message = "The quotation branch is unavailable."
                    });
                }

                var profile = await _service.GetInvoiceProfileAsync(
                    branchRecord.Id,
                    cancellationToken);
                if (profile == null)
                {
                    return NotFound();
                }

                Response.Headers.CacheControl = "no-store";
                return Ok(new BranchInvoiceProfileFieldsDto
                {
                    CompanyName = profile.CompanyName,
                    Address = profile.Address,
                    CountryCode = profile.CountryCode,
                    CompanyRegistrationNumber = profile.CompanyRegistrationNumber,
                    TaxRegistrationNumber = profile.TaxRegistrationNumber,
                    BankAccountName = profile.BankAccountName,
                    BankName = profile.BankName,
                    BankAccountNumber = profile.BankAccountNumber,
                    BankIban = profile.BankIban,
                    BankSwiftCode = profile.BankSwiftCode,
                    Phone = profile.Phone,
                    Email = profile.Email,
                    InvoiceNotes = profile.InvoiceNotes
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }

        }

        [HttpGet("purchase-order-document-profile")]
        public async Task<IActionResult> GetPurchaseOrderDocumentProfile(
            [FromQuery] string branch,
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/purchases/orders", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                if (string.IsNullOrWhiteSpace(branch) || !scope.Allows(branch))
                {
                    return StatusCode(403);
                }

                var branchRecord = await _service.GetByNameAsync(branch, cancellationToken);
                if (branchRecord == null || !branchRecord.IsActive)
                {
                    return NotFound(new
                    {
                        message = "The purchase order branch is unavailable."
                    });
                }

                var profile = await _service.GetInvoiceProfileAsync(
                    branchRecord.Id,
                    cancellationToken);
                if (profile == null)
                {
                    return NotFound(new
                    {
                        message = "The branch document details are unavailable."
                    });
                }

                Response.Headers.CacheControl = "no-store";
                return Ok(new BranchInvoiceProfileFieldsDto
                {
                    CompanyName = profile.CompanyName,
                    Address = profile.Address,
                    CountryCode = profile.CountryCode,
                    CompanyRegistrationNumber = profile.CompanyRegistrationNumber,
                    TaxRegistrationNumber = profile.TaxRegistrationNumber,
                    Phone = profile.Phone,
                    Email = profile.Email
                });
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }

        }

        [HttpGet("{id:int}/invoice-profile")]
        public async Task<IActionResult> GetInvoiceProfile(
            int id,
            [FromServices] FinanceCompanyAccess access,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/settings/organization", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var profile = await _service.GetInvoiceProfileAsync(
                    id,
                    cancellationToken);

                if (profile != null && !scope.Allows(profile.BranchName))
                {
                    return StatusCode(403);
                }

                return profile == null
                    ? NotFound(new
                    {
                        message = "Active branch not found."
                    })
                    : Ok(profile);
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }

        [HttpPut("{id:int}/invoice-profile")]
        public async Task<IActionResult> UpdateInvoiceProfile(
            int id,
            [FromServices] FinanceCompanyAccess access,
            [FromBody] UpdateBranchInvoiceProfileDto dto,
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = await access.GetAsync(Request, "/settings/organization", cancellationToken);
                if (scope.Status != 200)
                {
                    return StatusCode(scope.Status);
                }

                var existing = await _service.GetInvoiceProfileAsync(id, cancellationToken);
                if (existing == null)
                {
                    return NotFound(new { message = "Active branch not found." });
                }

                if (!scope.AllowsAction(existing.BranchName, scope.EditableBranches))
                {
                    return StatusCode(403);
                }

                var profile = await _service.UpdateInvoiceProfileAsync(
                    id,
                    dto,
                    cancellationToken);

                return profile == null
                    ? NotFound(new
                    {
                        message = "Active branch not found."
                    })
                    : Ok(profile);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new
                {
                    message = "Branch details changed since you opened them. Reload the branch before saving."
                });
            }
        }

        [HttpGet]
        [FinancePageAccess("/settings/organization", "/sales/invoices", "/sales/estimates", "/purchases/orders", "/purchases/bills", "/sales/payments")]
        public async Task<IActionResult> GetActive(
            CancellationToken cancellationToken)
        {
            try
            {
                var branches = await _service.GetActiveAsync(
                    cancellationToken);

                var scope = FinancePageAccessFilter.Scope(HttpContext);
                return Ok(branches.Where(branch => scope.Allows(branch.Name)).Select(branch => new
                {
                    branch.Id,
                    branch.Name,
                    branch.CountryCode,
                    branch.AccountingCompanyId,
                    branch.IsActive
                }));
            }
            catch (Exception exception)
                when (RequestCancellation.IsCancellation(exception, cancellationToken))
            {
                return StatusCode(499);
            }
        }
    }
}
