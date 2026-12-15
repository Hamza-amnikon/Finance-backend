using System.ComponentModel.DataAnnotations;

namespace SalesInvoiceService.API.Models
{
    public class SalesInvoicePayment
    {
        [MaxLength(10)]
        public string? SettlementType { get; set; }

        public int? BankAccountId { get; set; }

        public decimal? BankAmount { get; set; }

        public decimal BankChargeAmount { get; set; }

        [MaxLength(160)]
        public string? BankAccountName { get; set; }

        [MaxLength(3)]
        public string? BankCurrency { get; set; }

        public int? BankTransactionId { get; set; }

        [MaxLength(20)]
        public string Status { get; set; } = "Recorded";

        public DateTime? VoidedDate { get; set; }

        public DateTime? EmailSentAtUtc { get; set; }

        [MaxLength(1000)]
        public string VoidReason { get; set; } = string.Empty;

        public int Id { get; set; }

        [MaxLength(50)]
        public string? PaymentNumber { get; set; }

        public int SalesInvoiceId { get; set; }

        // Identifies one submission to prevent duplicate payments on retry.
        public Guid RequestId { get; set; }

        public DateOnly PaymentDate { get; set; }

        public decimal Amount { get; set; }

        [Required]
        [MaxLength(3)]
        public string Currency { get; set; } = string.Empty;

        [Required]
        [MaxLength(50)]
        public string PaymentMode { get; set; } = string.Empty;

        [MaxLength(200)]
        public string Reference { get; set; } = string.Empty;

        [MaxLength(2000)]
        public string Notes { get; set; } = string.Empty;

        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;

        public SalesInvoice SalesInvoice { get; set; } = null!;
    }
}
