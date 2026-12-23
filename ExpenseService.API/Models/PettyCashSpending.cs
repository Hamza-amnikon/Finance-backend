using System.ComponentModel.DataAnnotations;

namespace ExpenseService.API.Models
{
    public class PettyCashSpending
    {
        public int Id { get; set; }
        public Guid RequestId { get; set; }
        public int CompanyId { get; set; }
        [MaxLength(3)]
        public string Currency { get; set; } = "";
        public DateOnly Date { get; set; }
        public decimal Amount { get; set; }
        [MaxLength(160)]
        public string PaidTo { get; set; } = "";
        [MaxLength(80)]
        public string Category { get; set; } = "";
        [MaxLength(500)]
        public string Purpose { get; set; } = "";
        [MaxLength(1000)]
        public string Notes { get; set; } = "";
        [MaxLength(160)]
        public string Reference { get; set; } = "";
        [MaxLength(20)]
        public string Status { get; set; } = "Recorded";
        [MaxLength(500)]
        public string VoidReason { get; set; } = "";
        [MaxLength(200)]
        public string CreatedBy { get; set; } = "";
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAtUtc { get; set; }
        [MaxLength(200)]
        public string? ReceiptName { get; set; }
        [MaxLength(100)]
        public string? ReceiptContentType { get; set; }
        public byte[]? ReceiptContent { get; set; }
        public byte[] RowVersion { get; set; } = [];
    }
}
