using System.ComponentModel.DataAnnotations;

namespace AccountingService.API.DTOs
{
    public class IndiaGstSetupRequest
    {
        [Range(1, int.MaxValue)]
        public int CompanyId { get; set; }
    }
}
