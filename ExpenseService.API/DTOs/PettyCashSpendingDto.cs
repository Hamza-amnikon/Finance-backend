using System.ComponentModel.DataAnnotations;

namespace ExpenseService.API.DTOs
{
    public class PettyCashSpendingDto
    {
        public Guid RequestId { get; set; }
        [Range(1, int.MaxValue)]
        public int CompanyId { get; set; }
        [Required]
        [RegularExpression("^[A-Z]{3}$")]
        public string Currency { get; set; } = "";
        public DateOnly Date { get; set; }
        [Range(typeof(decimal), "0.0001", "999999999999.9999")]
        public decimal Amount { get; set; }
        [Required]
        [MaxLength(160)]
        public string PaidTo { get; set; } = "";
        [Required]
        [MaxLength(80)]
        public string Category { get; set; } = "";
        [Required]
        [MaxLength(500)]
        public string Purpose { get; set; } = "";
        [MaxLength(1000)]
        public string Notes { get; set; } = "";
        [MaxLength(160)]
        public string Reference { get; set; } = "";
    }

    public class PettyCashVoidDto
    {
        [Required]
        [MinLength(8)]
        [MaxLength(8)]
        public byte[] RowVersion { get; set; } = [];
        [Required]
        [MaxLength(500)]
        public string Reason { get; set; } = "";
    }
}
