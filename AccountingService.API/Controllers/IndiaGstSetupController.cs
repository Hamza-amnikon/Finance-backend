using System.ComponentModel.DataAnnotations;
using AccountingService.API.DTOs;
using AccountingService.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace AccountingService.API.Controllers
{
    [ApiController]
    [Route("api/tax-settings/gst-setup")]
    [ServiceFilter(typeof(TaxSettingsAccessFilter))]
    public class IndiaGstSetupController : ControllerBase
    {
        private readonly IndiaGstSetupService _service;

        public IndiaGstSetupController(IndiaGstSetupService service)
        {
            _service = service;
        }

        [HttpPost]
        public async Task<IActionResult> Setup(
            IndiaGstSetupRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                await _service.SetupAsync(
                    request.CompanyId,
                    cancellationToken);

                return Ok(new
                {
                    message = "India CGST, SGST, and IGST accounts are ready. " +
                        "Create tax rates with the appropriate effective dates."
                });
            }
            catch (ValidationException exception)
            {
                return BadRequest(new
                {
                    message = exception.Message
                });
            }
            catch (SqlException exception) when (exception.Number == 1205)
            {
                return Conflict(new
                {
                    message = "Another setup is being saved. Refresh and retry."
                });
            }
        }
    }
}
