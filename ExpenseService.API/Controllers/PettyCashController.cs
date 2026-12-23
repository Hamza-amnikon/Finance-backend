using System.ComponentModel.DataAnnotations;
using ExpenseService.API.Data;
using ExpenseService.API.DTOs;
using ExpenseService.API.Models;
using ExpenseService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Http;

namespace ExpenseService.API.Controllers
{
    [ApiController]
    [Route("api/expenses/petty-cash")]
    [ServiceFilter(typeof(PettyCashAccessFilter))]
    public class PettyCashController(ExpenseDbContext context, PettyCashService service) : ControllerBase
    {
        private FinanceCompanyScope Scope => (FinanceCompanyScope)HttpContext.Items[typeof(PettyCashAccessFilter)]!;

        [HttpGet("summary")]
        public Task<IActionResult> Summary(CancellationToken cancellationToken) => Handle(async () =>
        {
            var companies = await context.Companies.AsNoTracking()
                .Where(row => Scope.CompanyIds == null || Scope.CompanyIds.Contains(row.Id)).ToListAsync(cancellationToken);
            var ids = companies.Select(row => row.Id).ToArray();
            var today = DateOnly.FromDateTime(DateTime.Today);
            var funding = await context.Expenses.AsNoTracking().Where(row => ids.Contains(row.CompanyId) &&
                row.IsPettyCashFunding && row.Status == "Recorded" && row.Date <= today)
                .Select(row => new { row.CompanyId, row.Currency, row.Amount }).ToListAsync(cancellationToken);
            var spending = await context.PettyCashSpendings.AsNoTracking().Where(row => ids.Contains(row.CompanyId) &&
                row.Status == "Recorded" && row.Date <= today)
                .Select(row => new { row.CompanyId, row.Currency, row.Amount }).ToListAsync(cancellationToken);
            return Ok(companies.SelectMany(company => funding.Where(row => row.CompanyId == company.Id).Select(row => row.Currency)
                .Concat(spending.Where(row => row.CompanyId == company.Id).Select(row => row.Currency)).Append(company.Currency).Distinct()
                .Select(currency =>
                {
                    var added = funding.Where(row => row.CompanyId == company.Id && row.Currency == currency).Sum(row => row.Amount);
                    var spent = spending.Where(row => row.CompanyId == company.Id && row.Currency == currency).Sum(row => row.Amount);
                    return new { CompanyId = company.Id, CompanyName = company.Name, Currency = currency, Added = added, Spent = spent, Remaining = added - spent };
                })).ToList());
        });

        [HttpGet]
        public Task<IActionResult> Get([FromQuery, Range(1, int.MaxValue)] int companyId,
            [FromQuery, Required, RegularExpression("^[A-Z]{3}$")] string currency,
            [FromQuery] DateOnly? month, CancellationToken cancellationToken) => Handle(async () =>
        {
            var selected = month ?? DateOnly.FromDateTime(DateTime.Today);
            if (selected.Year < 1900 || selected.Year > 9998)
            {
                throw new ValidationException("Choose a valid month.");
            }
            return Ok(await service.GetAsync(companyId, currency, selected, cancellationToken));
        });

        [HttpPost("spending")]
        public Task<IActionResult> Record(PettyCashSpendingDto dto, CancellationToken cancellationToken) => Handle(async () =>
            Ok(Response(await service.RecordAsync(dto, Scope.ActorId!, cancellationToken))));

        [HttpPost("spending/{id:int}/void")]
        public Task<IActionResult> Void(int id, PettyCashVoidDto dto, CancellationToken cancellationToken) => Handle(async () =>
            Ok(Response(await service.VoidAsync(id, dto, cancellationToken))));

        [HttpPost("spending/{id:int}/receipt")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public Task<IActionResult> Upload(int id, IFormFile file, [FromForm] string rowVersion, CancellationToken cancellationToken) => Handle(async () =>
        {
            var row = await context.PettyCashSpendings.SingleAsync(row => row.Id == id, cancellationToken);
            ExpenseHelper.CheckVersion(row.RowVersion, Version(rowVersion));
            if (row.Status != "Recorded" || file.Length <= 0 || file.Length > 5 * 1024 * 1024)
            {
                throw new ValidationException("Attach a PDF, PNG, JPEG or WebP receipt up to 5 MB to an active spending record.");
            }
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            var bytes = stream.ToArray();
            var type = bytes.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
                : bytes.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png"
                : bytes.AsSpan().StartsWith(new byte[] {255,216,255}) ? "image/jpeg"
                : bytes.Length >= 12 && bytes.AsSpan(0,4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8,4).SequenceEqual("WEBP"u8) ? "image/webp" : null;
            if (type == null)
            {
                throw new ValidationException("Choose a PDF, PNG, JPEG or WebP receipt.");
            }
            row.ReceiptName = Path.GetFileName(file.FileName)[..Math.Min(Path.GetFileName(file.FileName).Length,200)];
            row.ReceiptContentType = type;
            row.ReceiptContent = bytes;
            await context.SaveChangesAsync(cancellationToken);
            return Ok(Response(row));
        });

        [HttpGet("spending/{id:int}/receipt")]
        public Task<IActionResult> Receipt(int id, CancellationToken cancellationToken) => Handle(async () =>
        {
            var row = await context.PettyCashSpendings.AsNoTracking().SingleAsync(row => row.Id == id, cancellationToken);
            if (row.ReceiptContent == null)
            {
                return NotFound();
            }
            return File(row.ReceiptContent, row.ReceiptContentType!, row.ReceiptName);
        });

        private static byte[] Version(string value)
        {
            try
            {
                return Convert.FromBase64String(value);
            }
            catch (FormatException)
            {
                throw new ValidationException("Refresh this spending record before trying again.");
            }
        }

        private static object Response(PettyCashSpending row) => new
        {
            row.Id, row.RequestId, row.CompanyId, row.Currency, row.Date, row.Amount, row.PaidTo, row.Category,
            row.Purpose, row.Notes, row.Reference, row.Status, row.VoidReason, row.ReceiptName, row.RowVersion
        };

        private async Task<IActionResult> Handle(Func<Task<IActionResult>> action)
        {
            try
            {
                return await action();
            }
            catch (ValidationException exception)
            {
                return BadRequest(new { message = exception.Message });
            }
            catch (KeyNotFoundException)
            {
                return NotFound();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { message = "The record changed. Refresh and try again." });
            }
            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                return Conflict(new { message = "This request was already saved. Refresh to view it." });
            }
            catch (SqlException exception) when (exception.Number is 1205 or 51004)
            {
                return Conflict(new { message = "Petty cash is being updated. Please retry." });
            }
            catch (Exception exception) when (RequestCancellation.IsCancellation(exception, HttpContext.RequestAborted))
            {
                return StatusCode(499);
            }
        }
    }
}
